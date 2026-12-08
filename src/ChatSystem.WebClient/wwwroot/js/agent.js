(() => {
  const apiBase = window.APP_CONFIG?.chatServiceUrl || 'http://localhost:5001';

  const agentNameInput = document.getElementById('agentNameInput');
  const connectBtn = document.getElementById('connectBtn');
  const reloadListBtn = document.getElementById('reloadListBtn');
  const filterTabs = document.getElementById('filterTabs');
  const convList = document.getElementById('convList');
  const chatTitle = document.getElementById('chatTitle');
  const chatSubtitle = document.getElementById('chatSubtitle');
  const statusBadge = document.getElementById('statusBadge');
  const signalrBadge = document.getElementById('signalrBadge');
  const joinBtn = document.getElementById('joinBtn');
  const closeBtn = document.getElementById('closeBtn');
  const messagesContainer = document.getElementById('messagesContainer');
  const messageForm = document.getElementById('messageForm');
  const messageInput = document.getElementById('messageInput');
  const sendBtn = document.getElementById('sendBtn');
  const errorBox = document.getElementById('errorBox');

  let currentFilter = '';
  let conversations = [];
  let selectedConv = null;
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

  function statusBadgeClass(status) {
    return status === 'Waiting' ? 'badge-waiting' :
           status === 'Active' ? 'badge-active' : 'badge-closed';
  }

  function renderConversationList() {
    const filtered = currentFilter
      ? conversations.filter(c => c.status === currentFilter)
      : conversations;

    if (filtered.length === 0) {
      convList.innerHTML = '<div class="muted">Không có phiên hỗ trợ nào phù hợp.</div>';
      return;
    }

    convList.innerHTML = '';
    filtered.forEach(conv => {
      const item = document.createElement('div');
      item.className = `conv-item${selectedConv?.id === conv.id ? ' selected' : ''}`;
      item.innerHTML = `
        <div class="conv-item-header">
          <strong>${escapeHtml(conv.customerName)}</strong>
          <span class="badge ${statusBadgeClass(conv.status)}">${escapeHtml(conv.status)}</span>
        </div>
        <div>${escapeHtml(conv.subject)}</div>
        <div class="conv-meta">
          ${conv.agentName ? `NV: ${escapeHtml(conv.agentName)}` : 'Chưa có nhân viên'} • ${conv.messageCount} tin nhắn
          ${conv.historySynced ? ' • History ✓' : ''}
        </div>
      `;
      item.addEventListener('click', () => selectConversation(conv.id));
      convList.appendChild(item);
    });
  }

  function updateHeaderUI(conv) {
    selectedConv = conv;
    chatTitle.textContent = `${conv.subject} — ${conv.customerName}`;
    const agentInfo = conv.agentName ? `Nhân viên: ${conv.agentName}` : 'Chưa có nhân viên tiếp nhận';
    const historyInfo = conv.historySynced
      ? ` • HistoryWorker đã lưu (${formatTime(conv.historyLastUpdatedAt)})`
      : ' • Đang đồng bộ HistoryWorker...';
    chatSubtitle.textContent = `ID: ${conv.id} • ${agentInfo}${historyInfo}`;

    statusBadge.textContent = conv.status;
    statusBadge.className = `badge ${statusBadgeClass(conv.status)}`;

    joinBtn.style.display = conv.status === 'Waiting' ? 'inline-flex' : 'none';
    closeBtn.style.display = conv.status !== 'Closed' ? 'inline-flex' : 'none';

    const canChat = conv.status === 'Active';
    messageInput.disabled = !canChat;
    sendBtn.disabled = !canChat;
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

  async function loadConversations() {
    setError('');
    try {
      const res = await fetch(`${apiBase}/conversations`);
      if (!res.ok) throw new Error('Không thể tải danh sách phiên.');
      conversations = await res.json();
      renderConversationList();
    } catch (err) {
      setError(err.message);
    }
  }

  async function selectConversation(conversationId) {
    setError('');
    try {
      const [convRes, msgRes] = await Promise.all([
        fetch(`${apiBase}/conversations/${conversationId}`),
        fetch(`${apiBase}/conversations/${conversationId}/messages`)
      ]);

      if (!convRes.ok || !msgRes.ok) {
        throw new Error('Không thể tải chi tiết phiên hỗ trợ.');
      }

      const conv = await convRes.json();
      const msgPayload = await msgRes.json();

      upsertConversationInList(conv);
      updateHeaderUI(conv);
      renderConversationList();

      messagesContainer.innerHTML = '';
      renderedMessageIds.clear();
      msgPayload.messages.forEach(appendMessage);

      if (conv.status === 'Closed') {
        const note = document.createElement('div');
        note.className = 'msg msg-system';
        note.textContent = `Tra cứu lịch sử (${msgPayload.source}) • Tổng cộng ${msgPayload.totalMessages} tin nhắn.`;
        messagesContainer.appendChild(note);
      } else if (conv.status === 'Active' && connection?.state === signalR.HubConnectionState.Connected) {
        const agentName = agentNameInput.value.trim() || 'Agent';
        await connection.invoke('JoinConversation', conv.id, agentName, 'Agent');
      }
    } catch (err) {
      setError(err.message);
    }
  }

  function upsertConversationInList(conv) {
    const idx = conversations.findIndex(c => c.id === conv.id);
    if (idx >= 0) {
      conversations[idx] = conv;
    } else {
      conversations.unshift(conv);
    }
  }

  async function ensureSignalrConnected() {
    const agentName = agentNameInput.value.trim();
    if (!agentName) {
      throw new Error('Vui lòng nhập tên nhân viên.');
    }

    if (connection && connection.state === signalR.HubConnectionState.Connected) {
      return;
    }

    if (!connection) {
      connection = new signalR.HubConnectionBuilder()
        .withUrl(`${apiBase}/hubs/chat`)
        .withAutomaticReconnect()
        .build();

      connection.on('ConversationCreated', (conv) => {
        upsertConversationInList(conv);
        renderConversationList();
      });

      connection.on('ConversationUpdated', (conv) => {
        upsertConversationInList(conv);
        if (selectedConv && selectedConv.id === conv.id) {
          updateHeaderUI(conv);
        }
        renderConversationList();
      });

      connection.on('ConversationClosed', (conv) => {
        upsertConversationInList(conv);
        if (selectedConv && selectedConv.id === conv.id) {
          updateHeaderUI(conv);
        }
        renderConversationList();
      });

      connection.on('ReceiveMessage', (msg) => {
        if (selectedConv && msg.conversationId === selectedConv.id) {
          appendMessage(msg);
        }
      });

      connection.on('HubError', (err) => setError(err));
      connection.onreconnecting(() => setSignalrStatus('Đang kết nối lại...', 'badge-waiting'));
      connection.onreconnected(async () => {
        setSignalrStatus('Đã kết nối', 'badge-active');
        await connection.invoke('JoinAgentLobby', agentNameInput.value.trim() || 'Agent');
        if (selectedConv && selectedConv.status === 'Active') {
          await connection.invoke('JoinConversation', selectedConv.id, agentNameInput.value.trim() || 'Agent', 'Agent');
        }
      });
      connection.onclose(() => setSignalrStatus('Mất kết nối', 'badge-danger'));
    }

    await connection.start();
    await connection.invoke('JoinAgentLobby', agentName);
    setSignalrStatus('Đã kết nối', 'badge-active');
  }

  connectBtn.addEventListener('click', async () => {
    setError('');
    try {
      await ensureSignalrConnected();
      await loadConversations();
    } catch (err) {
      setError(err.message);
    }
  });

  reloadListBtn.addEventListener('click', loadConversations);

  filterTabs.addEventListener('click', (e) => {
    const btn = e.target.closest('button[data-status]');
    if (!btn) return;
    currentFilter = btn.dataset.status || '';
    filterTabs.querySelectorAll('.tab-btn').forEach(b => b.classList.remove('active'));
    btn.classList.add('active');
    renderConversationList();
  });

  joinBtn.addEventListener('click', async () => {
    if (!selectedConv) return;
    setError('');
    try {
      await ensureSignalrConnected();
      const agentName = agentNameInput.value.trim();
      await connection.invoke('JoinConversation', selectedConv.id, agentName, 'Agent');
    } catch (err) {
      setError(err.message);
    }
  });

  messageForm.addEventListener('submit', async (e) => {
    e.preventDefault();
    if (!selectedConv || selectedConv.status !== 'Active') return;
    const content = messageInput.value.trim();
    if (!content) return;

    try {
      await ensureSignalrConnected();
      const agentName = agentNameInput.value.trim();
      await connection.invoke('SendMessage', selectedConv.id, agentName, 'Agent', content);
      messageInput.value = '';
      messageInput.focus();
    } catch (err) {
      setError(err.message);
    }
  });

  closeBtn.addEventListener('click', async () => {
    if (!selectedConv) return;
    setError('');
    try {
      const agentName = agentNameInput.value.trim() || 'Agent';
      const res = await fetch(`${apiBase}/conversations/${selectedConv.id}/close`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          closedBy: agentName,
          reason: 'Nhân viên tư vấn đã hoàn tất hỗ trợ.'
        })
      });
      if (!res.ok) {
        const err = await res.json();
        throw new Error(err.error || 'Không thể đóng phiên.');
      }
      await selectConversation(selectedConv.id);
    } catch (err) {
      setError(err.message);
    }
  });

  // Initial load + connect lobby automatically
  loadConversations();
  ensureSignalrConnected().catch(() => {});
})();
