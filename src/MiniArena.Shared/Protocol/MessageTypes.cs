namespace MiniArena.Shared.Protocol;

public static class MessageTypes
{
    public const char FieldSeparator = '|';

    public const string Join = "JOIN";
    public const string Move = "MOVE";
    public const string Chat = "CHAT";
    public const string Quit = "QUIT";

    public const string Welcome = "WELCOME";
    public const string Position = "POS";
    public const string Item = "ITEM";
    public const string Taken = "TAKEN";
    public const string Score = "SCORE";
    public const string GameOver = "GAMEOVER";
    public const string Left = "LEFT";
    public const string Match = "MATCH";

    // Node-to-node messages (brief section 6.2) and the extensions listed in the protocol specification.
    public const string Replicate = "REPL";
    public const string Claim = "CLAIM";
    public const string Ack = "ACK";
    public const string Nack = "NACK";
    public const string Heartbeat = "HB";
    public const string Hello = "HELLO";
    public const string SyncRequest = "SYNCREQ";
    public const string Snapshot = "SNAPSHOT";
    public const string State = "STATE";
}

public static class ErrorCodes
{
    public const string Prefix = "ERROR:";

    public const string ServerFull = "ERROR:SERVER_FULL";
    public const string InvalidMove = "ERROR:INVALID_MOVE";
    public const string ItemTaken = "ERROR:ITEM_TAKEN";

    // Extensions to the brief's protocol, documented in docs/protocol/protocol-specification.md.
    public const string BadCommand = "ERROR:BAD_COMMAND";
    public const string NotJoined = "ERROR:NOT_JOINED";
    public const string AlreadyJoined = "ERROR:ALREADY_JOINED";
    public const string InvalidName = "ERROR:INVALID_NAME";
}
