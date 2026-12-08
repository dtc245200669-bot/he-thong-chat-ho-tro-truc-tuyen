(() => {
  const apiBase = window.APP_CONFIG?.chatServiceUrl || 'http://localhost:5001';

  const createForm = document.getElementById('createForm');
  const messageForm = document.getElementById('messageForm');
  const messageInput = document.getElementById('messageInput');
  const sendBtn = document.getElementById('sendBtn');
  const closeConvBtn = document.getElementById('closeConvBtn');
  const refreshHistoryBtn = document.getElementById('refreshHistoryBtn');
  const loadExistingBtn = document.getElementById('loadExistingBtn');
  const existingConvIdInput = document.getElementById('existingConvId');
  const messagesContainer = document.getElementById('messagesContainer');
  const chatTitle = document.getElementById('chatTitle');
  const chatSubtitle = document.getElementById('chatSubtitle');
  const statusBadge = document.getElementById('statusBadge');
  const signalrBadge = document.getElementById('signalrBadge');
  const errorBox = document.getElementById('errorBox');

  let currentConversation = null;
  let currentCustomerName = '';
  let connection = null;
  const renderedMessageIds = new Set();

  function escapeHtml(text) {
    const div = document.createElement('div');
    div.textContent = text ?? '';
    return div.innerHTML;
  }

  function formatTime(iso) {
    if (!iso) return '';
    return new Date(iso).toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  }

  function setError(msg) {
    errorBox.textContent = msg || '';
  }

  function setSignalrStatus(text, badgeClass) {
    signalrBadge.textContent = `SignalR: ${text}`;
    signalrBadge.className = `badge ${badgeClass}`;
  }

  function updateStatusUI(conv) {
    currentConversation = conv;
    chatTitle.textContent = `${conv.subject} (${conv.customerName})`;
    const agentText = conv.agentName ? `Nhân viên: ${conv.agentName}` : 'Đang chờ nhân viên tiếp nhận...';
    const historyText = conv.historySynced ? ' • History Worker: Đã đồng bộ' : '';
    chatSubtitle.textContent = `ID: ${conv.id} • ${agentText}${historyText}`;

    const badgeMap = {
      Waiting: 'badge-waiting',
      Active: 'badge-active',
      Closed: 'badge-closed'
    };
    statusBadge.textContent = conv.status;
    statusBadge.className = `badge ${badgeMap[conv.status] || 'badge-closed'}`;

    const isClosed = conv.status === 'Closed';
    messageInput.disabled = isClosed;
    sendBtn.disabled = isClosed;
    closeConvBtn.style.display = isClosed ? 'none' : 'inline-flex';
    refreshHistoryBtn.style.display = 'inline-flex';
  }

  function appendMessage(msg) {
    if (renderedMessageIds.has(msg.id)) return;
    renderedMessageIds.add(msg.id);

    const role = (msg.senderRole || '').toLowerCase();
    const cssClass = role === 'customer' ? 'msg-customer' :
                     role === 'agent' ? 'msg-agent' : 'msg-system';

    const el = document.createElement('div');
    el.className = `msg ${cssClass}`;

    if (role === 'system') {
      el.innerHTML = `${escapeHtml(msg.content)} <span class="muted">(${formatTime(msg.sentAt)})</span>`;
    } else {
      el.innerHTML = `
        <div class="msg-header">
          <strong>${escapeHtml(msg.senderName)} (${escapeHtml(msg.senderRole)})</strong>
          <span>${formatTime(msg.sentAt)}</span>
        </div>
        <div>${escapeHtml(msg.content)}</div>
      `;
    }

    messagesContainer.appendChild(el);
    messagesContainer.scrollTop = messagesContainer.scrollHeight;
  }

  async function ensureSignalrConnected() {
    if (connection && connection.state === signalR.HubConnectionState.Connected) {
      return;
    }

    if (!connection) {
      connection = new signalR.HubConnectionBuilder()
        .withUrl(`${apiBase}/hubs/chat`)
        .withAutomaticReconnect()
        .build();

      connection.on('ReceiveMessage', (msg) => {
        if (currentConversation && msg.conversationId === currentConversation.id) {
          appendMessage(msg);
        }
      });

      connection.on('ConversationUpdated', (conv) => {
        if (currentConversation && conv.id === currentConversation.id) {
          updateStatusUI(conv);
        }
      });

      connection.on('ConversationClosed', (conv) => {
        if (currentConversation && conv.id === currentConversation.id) {
          updateStatusUI(conv);
        }
      });

      connection.on('HubError', (err) => {
        setError(err);
      });

      connection.onreconnecting(() => setSignalrStatus('Đang kết nối lại...', 'badge-waiting'));
      connection.onreconnected(async () => {
        setSignalrStatus('Đã kết nối', 'badge-active');
        if (currentConversation) {
          await connection.invoke('JoinConversation', currentConversation.id, currentCustomerName, 'Customer');
        }
      });
      connection.onclose(() => setSignalrStatus('Mất kết nối', 'badge-danger'));
    }

    await connection.start();
    setSignalrStatus('Đã kết nối', 'badge-active');
  }

  async function loadMessages(conversationId) {
    const res = await fetch(`${apiBase}/conversations/${conversationId}/messages`);
    if (!res.ok) {
      throw new Error('Không thể tải tin nhắn hội thoại.');
    }
    const payload = await res.json();
    messagesContainer.innerHTML = '';
    renderedMessageIds.clear();

    if (payload.messages.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'msg msg-system';
      empty.textContent = 'Phiên hỗ trợ đã được tạo. Chưa có tin nhắn nào.';
      messagesContainer.appendChild(empty);
    } else {
      payload.messages.forEach(appendMessage);
    }

    if (payload.status === 'Closed') {
      const sourceNote = document.createElement('div');
      sourceNote.className = 'msg msg-system';
      sourceNote.textContent = `Nguồn tra cứu lịch sử: ${payload.source} (${payload.totalMessages} tin nhắn)`;
      messagesContainer.appendChild(sourceNote);
    }
  }

  async function openConversation(convId) {
    setError('');
    const res = await fetch(`${apiBase}/conversations/${convId}`);
    if (!res.ok) {
      throw new Error('Không tìm thấy phiên hỗ trợ.');
    }
    const conv = await res.json();
    currentCustomerName = conv.customerName;
    existingConvIdInput.value = conv.id;

    updateStatusUI(conv);
    await loadMessages(conv.id);

    if (conv.status !== 'Closed') {
      await ensureSignalrConnected();
      await connection.invoke('JoinConversation', conv.id, currentCustomerName, 'Customer');
    }
  }

  createForm.addEventListener('submit', async (e) => {
    e.preventDefault();
    setError('');

    const customerName = document.getElementById('customerName').value.trim();
    const subject = document.getElementById('subject').value.trim();
    const initialMessage = document.getElementById('initialMessage').value.trim();

    try {
      const res = await fetch(`${apiBase}/conversations`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          customerName,
          subject,
          initialMessage: initialMessage || null
        })
      });

      const data = await res.json();
      if (!res.ok) {
        throw new Error(data.error || 'Tạo phiên thất bại.');
      }

      document.getElementById('initialMessage').value = '';
      await openConversation(data.id);
    } catch (err) {
      setError(err.message);
    }
  });

  loadExistingBtn.addEventListener('click', async () => {
    const id = existingConvIdInput.value.trim();
    if (!id) {
      setError('Vui lòng nhập Conversation ID.');
      return;
    }
    try {
      await openConversation(id);
    } catch (err) {
      setError(err.message);
    }
  });

  messageForm.addEventListener('submit', async (e) => {
    e.preventDefault();
    if (!currentConversation || currentConversation.status === 'Closed') return;

    const content = messageInput.value.trim();
    if (!content) return;

    try {
      await ensureSignalrConnected();
      await connection.invoke('SendMessage', currentConversation.id, currentCustomerName, 'Customer', content);
      messageInput.value = '';
      messageInput.focus();
    } catch (err) {
      setError(err.message);
    }
  });

  closeConvBtn.addEventListener('click', async () => {
    if (!currentConversation) return;
    try {
      const res = await fetch(`${apiBase}/conversations/${currentConversation.id}/close`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          closedBy: currentCustomerName || 'Customer',
          reason: 'Khách hàng chủ động kết thúc phiên.'
        })
      });
      if (!res.ok) {
        const err = await res.json();
        throw new Error(err.error || 'Không thể đóng phiên.');
      }
    } catch (err) {
      setError(err.message);
    }
  });

  refreshHistoryBtn.addEventListener('click', async () => {
    if (!currentConversation) return;
    try {
      await openConversation(currentConversation.id);
    } catch (err) {
      setError(err.message);
    }
  });
})();
