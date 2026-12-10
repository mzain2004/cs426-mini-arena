namespace MiniArena.Shared.Game;

/// <summary>Fixed rules from the project brief (section 6.3). These are not deployment settings.</summary>
public static class GameRules
{
    public const int GridSize = 20;
    public const int MaxPlayers = 4;
    public const int MaxNameLength = 16;
    public const int MaxChatLength = 200;

    public static bool IsInsideGrid(int x, int y) =>
        x >= 0 && x < GridSize && y >= 0 && y < GridSize;
}
