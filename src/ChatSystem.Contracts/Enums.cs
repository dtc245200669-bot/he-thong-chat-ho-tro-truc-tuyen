namespace ChatSystem.Contracts;

public enum ConversationStatus
{
    Waiting = 0,
    Active = 1,
    Closed = 2
}

public enum SenderRole
{
    Customer = 0,
    Agent = 1,
    System = 2
}
