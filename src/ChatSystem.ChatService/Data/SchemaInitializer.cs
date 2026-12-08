using Microsoft.EntityFrameworkCore;

namespace ChatSystem.ChatService.Data;

public static class SchemaInitializer
{
    public static async Task InitializeWithRetryAsync(
        IServiceProvider services,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        const int maxAttempts = 15;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var scope = services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ChatDbContext>();

                const string sql = """
                    CREATE SCHEMA IF NOT EXISTS history;

                    CREATE TABLE IF NOT EXISTS public.conversations (
                        "Id" uuid PRIMARY KEY,
                        "CustomerName" character varying(100) NOT NULL,
                        "AgentName" character varying(100) NULL,
                        "Subject" character varying(200) NOT NULL,
                        "Status" character varying(20) NOT NULL,
                        "CreatedAt" timestamp with time zone NOT NULL,
                        "JoinedAt" timestamp with time zone NULL,
                        "ClosedAt" timestamp with time zone NULL
                    );
                    CREATE INDEX IF NOT EXISTS ix_conversations_status ON public.conversations ("Status");
                    CREATE INDEX IF NOT EXISTS ix_conversations_created_at ON public.conversations ("CreatedAt");

                    CREATE TABLE IF NOT EXISTS public.chat_messages (
                        "Id" uuid PRIMARY KEY,
                        "ConversationId" uuid NOT NULL REFERENCES public.conversations ("Id") ON DELETE CASCADE,
                        "SenderName" character varying(100) NOT NULL,
                        "SenderRole" character varying(20) NOT NULL,
                        "Content" character varying(4000) NOT NULL,
                        "SentAt" timestamp with time zone NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS ix_chat_messages_conv_sent ON public.chat_messages ("ConversationId", "SentAt");

                    CREATE TABLE IF NOT EXISTS public.outbox_events (
                        "Id" uuid PRIMARY KEY,
                        "EventType" character varying(100) NOT NULL,
                        "RoutingKey" character varying(100) NOT NULL,
                        "PayloadJson" text NOT NULL,
                        "CorrelationId" character varying(64) NOT NULL,
                        "CreatedAt" timestamp with time zone NOT NULL,
                        "PublishedAt" timestamp with time zone NULL,
                        "RetryCount" integer NOT NULL DEFAULT 0,
                        "LastError" text NULL
                    );
                    CREATE INDEX IF NOT EXISTS ix_outbox_events_published_at ON public.outbox_events ("PublishedAt");

                    CREATE TABLE IF NOT EXISTS history.conversation_histories (
                        "ConversationId" uuid PRIMARY KEY,
                        "CustomerName" character varying(100) NOT NULL,
                        "AgentName" character varying(100) NULL,
                        "Subject" character varying(200) NOT NULL,
                        "Status" character varying(20) NOT NULL,
                        "CreatedAt" timestamp with time zone NOT NULL,
                        "JoinedAt" timestamp with time zone NULL,
                        "ClosedAt" timestamp with time zone NULL,
                        "MessageCount" integer NOT NULL DEFAULT 0,
                        "LastMessageAt" timestamp with time zone NULL,
                        "LastMessagePreview" character varying(500) NULL,
                        "LastUpdatedAt" timestamp with time zone NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS history.conversation_history_messages (
                        "MessageId" uuid PRIMARY KEY,
                        "ConversationId" uuid NOT NULL,
                        "SenderName" character varying(100) NOT NULL,
                        "SenderRole" character varying(20) NOT NULL,
                        "Content" character varying(4000) NOT NULL,
                        "SentAt" timestamp with time zone NOT NULL,
                        "RecordedAt" timestamp with time zone NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS ix_history_messages_conv_sent
                        ON history.conversation_history_messages ("ConversationId", "SentAt");

                    CREATE TABLE IF NOT EXISTS history.processed_events (
                        "EventId" uuid PRIMARY KEY,
                        "EventType" character varying(100) NOT NULL,
                        "ProcessedAt" timestamp with time zone NOT NULL
                    );
                    """;

                await db.Database.ExecuteSqlRawAsync(sql, cancellationToken);
                logger.LogInformation("PostgreSQL schema verified and initialized.");
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex,
                    "PostgreSQL not ready yet (attempt {Attempt}/{MaxAttempts}). Retrying in 2s...",
                    attempt, maxAttempts);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }
}
