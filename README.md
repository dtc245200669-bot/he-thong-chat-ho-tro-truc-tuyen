# Hệ thống Chat Hỗ trợ Trực tuyến Phân tán (Đề tài 16)

Hệ thống chat hỗ trợ trực tuyến giữa **Khách hàng (Customer)** và **Nhân viên tư vấn (Agent)**, xây dựng trên **.NET 10**, **ASP.NET Core Minimal API**, **SignalR**, **RabbitMQ**, **Worker Service** và **PostgreSQL**, đóng gói hoàn chỉnh bằng **Docker & Docker Compose**.

---

## 1. Kiến trúc hệ thống

```mermaid
flowchart LR
    Cust["Customer Web Client<br/>(SignalR JS + REST)"] <-->|WebSocket / SignalR| Hub["Chat Service<br/>(Minimal API + SignalR Hub)"]
    Agent["Agent Web Client<br/>(SignalR JS + REST)"] <-->|WebSocket / SignalR| Hub
    Hub -->|Live State & Outbox| PG[("PostgreSQL<br/>(public + history)")]
    Hub -->|Publish Events| RMQ["RabbitMQ<br/>(chat.events -> chat.history.queue)"]
    RMQ -->|Consume + Ack / DLQ| Worker["History Worker<br/>(.NET 10 BackgroundService)"]
    Worker -->|Idempotent History Sync| PG
```

### Các thành phần độc lập
1. **`ChatSystem.Contracts`**: Thư viện dùng chung chứa DTO, Enum trạng thái (`Waiting`, `Active`, `Closed`), hằng số topology RabbitMQ và các Domain Event (`ConversationCreatedEvent`, `AgentJoinedEvent`, `MessageSentEvent`, `ConversationClosedEvent`).
2. **`ChatSystem.ChatService`** (Port `5001` -> `8080`):
   - ASP.NET Core Minimal API quản lý vòng đời phiên hỗ trợ và tra cứu lịch sử.
   - SignalR Hub (`/hubs/chat`) phân nhóm kết nối theo từng phiên (`conversation-{id}`) và phòng chờ nhân viên (`agents-lobby`).
   - Lưu trạng thái phiên, tin nhắn live và bảng `outbox_events` vào PostgreSQL, đồng thời phát sự kiện sang RabbitMQ.
3. **`ChatSystem.HistoryWorker`**:
   - .NET Worker Service độc lập lắng nghe queue `chat.history.queue`.
   - Xử lý **idempotent** (chống trùng lặp thông qua `history.processed_events`) để cập nhật bảng tổng hợp `history.conversation_histories` và lưu chi tiết tin nhắn vào `history.conversation_history_messages`.
   - Hỗ trợ retry tạm thời và đẩy message lỗi định dạng sang Dead-Letter Queue (`chat.history.dlq`).
4. **`ChatSystem.WebClient`** (Port `3000` -> `8080`):
   - Ứng dụng Web ASP.NET Core cung cấp giao diện trực quan cho Khách hàng (`/customer.html`) và Nhân viên (`/agent.html`), đọc URL cấu hình qua biến môi trường.

---

## 2. Cấu trúc thư mục

```text
support-chat-system/
├── SupportChatSystem.slnx
├── docker-compose.yml
├── .env.example
├── README.md
├── src/
│   ├── ChatSystem.Contracts/
│   ├── ChatSystem.ChatService/
│   │   └── Dockerfile
│   ├── ChatSystem.HistoryWorker/
│   │   └── Dockerfile
│   └── ChatSystem.WebClient/
│       └── Dockerfile
└── tests/
    └── ChatSystem.Tests/
```

---

## 3. API & SignalR Hub

### REST API (`ChatService`)

| Method | Endpoint | Mô tả |
|---|---|---|
| `POST` | `/conversations` | Tạo phiên hỗ trợ mới (`Waiting`), gửi kèm `initialMessage` nếu có |
| `GET` | `/conversations?status=` | Danh sách phiên hỗ trợ (lọc theo `Waiting`, `Active`, `Closed`) |
| `GET` | `/conversations/{id}` | Chi tiết một phiên hỗ trợ và trạng thái đồng bộ `HistoryWorker` |
| `GET` | `/conversations/{id}/messages` | Lấy danh sách tin nhắn; phiên `Closed` ưu tiên đọc từ kho lưu trữ `HistoryWorkerArchive` |
| `POST` | `/conversations/{id}/join` | Nhân viên tham gia phiên (`Waiting` -> `Active`) qua REST |
| `POST` | `/conversations/{id}/close` | Đóng phiên (`Closed`) và phát sự kiện `ConversationClosedEvent` |
| `GET` | `/health` | Kiểm tra trạng thái ChatService, PostgreSQL và RabbitMQ |

### SignalR Hub (`/hubs/chat`)
- **Client -> Server**:
  - `JoinAgentLobby(agentName)`
  - `JoinConversation(conversationId, participantName, role)`
  - `SendMessage(conversationId, senderName, senderRole, content)`
  - `LeaveConversation(conversationId, participantName)`
  - `CloseConversation(conversationId, closedBy, reason)`
- **Server -> Client**:
  - `ReceiveMessage`, `ConversationCreated`, `ConversationUpdated`, `ConversationClosed`, `HubError`

### RabbitMQ Topology
- Topic Exchange: `chat.events` (durable)
- Routing Keys: `conversation.created`, `conversation.joined`, `message.sent`, `conversation.closed`
- Main Queue: `chat.history.queue` (durable, bind `#`)
- Dead-Letter Exchange & Queue: `chat.events.dlx` -> `chat.history.dlq`

---

## 4. Hướng dẫn cài đặt và chạy bằng Docker Compose

### Yêu cầu
- Docker & Docker Compose
- (Tùy chọn chạy local ngoài Docker) .NET 10 SDK (`10.0+`)

### Khởi chạy toàn bộ hệ thống
```bash
# 1. (Tùy chọn) Tạo file .env từ mẫu nếu muốn đổi port/mật khẩu
cp .env.example .env

# 2. Build và khởi động tất cả container
docker compose up --build -d

# 3. Kiểm tra trạng thái các container
docker compose ps
```

### Truy cập các dịch vụ
- **Web Client (Trang chủ / Customer / Agent)**: http://localhost:3000
  - Khách hàng: http://localhost:3000/customer.html
  - Nhân viên tư vấn: http://localhost:3000/agent.html
- **Chat Service API & Health**: http://localhost:5001/health
- **RabbitMQ Management UI**: http://localhost:15672 (tài khoản mặc định: `guest` / `guest`)

### Xem log luồng xử lý phân tán
```bash
docker compose logs -f chat-service history-worker
```

---

## 5. Kịch bản kiểm thử khả năng chịu lỗi & phục hồi (Resilience)

1. **Khi `HistoryWorker` tạm dừng hoạt động**:
   ```bash
   docker compose stop history-worker
   ```
   - Khách hàng và nhân viên vẫn tạo phiên, chat SignalR thời gian thực và đóng phiên bình thường.
   - Các sự kiện tiếp tục nằm an toàn trong `chat.history.queue` trên RabbitMQ.
   - Khởi động lại worker:
     ```bash
     docker compose start history-worker
     ```
   - `HistoryWorker` tự động tiêu thụ toàn bộ backlog và cập nhật `history.conversation_histories` / `history.conversation_history_messages`.

2. **Khi `RabbitMQ` tạm dừng hoạt động**:
   ```bash
   docker compose stop rabbitmq
   ```
   - Chat thời gian thực qua SignalR và lưu trữ phiên trong PostgreSQL vẫn hoạt động không bị gián đoạn; sự kiện được giữ trong bảng `public.outbox_events`.
   - Khi RabbitMQ chạy lại (`docker compose start rabbitmq`), `OutboxDispatcherService` tự động đẩy tiếp các sự kiện chưa phát sang RabbitMQ để `HistoryWorker` xử lý.

---

## 6. Build và chạy Unit Test (.NET 10)

```bash
dotnet restore
dotnet build
dotnet test
```
