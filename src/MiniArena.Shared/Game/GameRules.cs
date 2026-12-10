namespace MiniArena.Shared.Game;

/// <summary>Fixed rules from the project brief (section 6.3). These are not deployment settings.</summary>
public static class GameRules
{
    public const int GridSize = 20;
    public const int MaxPlayers = 4;
    public const int MaxNameLength = 16;
    public const int MaxChatLength = 200;
    public const int MinActiveItems = 5;
    public const int MaxActiveItems = 6;
    public const int MaxRespawnDelayMs = 2000;

    /// <summary>Sent as the winner name when the top score is shared, so no player may use it as a name.</summary>
    public const string DrawResult = "DRAW";

    public static bool IsInsideGrid(int x, int y) =>
        x >= 0 && x < GridSize && y >= 0 && y < GridSize;
}
