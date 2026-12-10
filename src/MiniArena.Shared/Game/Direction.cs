namespace MiniArena.Shared.Game;

public enum Direction
{
    Up,
    Down,
    Left,
    Right
}

public static class DirectionExtensions
{
    // Row 0 is the top of the grid, so UP decreases y.
    public static (int Dx, int Dy) ToDelta(this Direction direction) => direction switch
    {
        Direction.Up => (0, -1),
        Direction.Down => (0, 1),
        Direction.Left => (-1, 0),
        Direction.Right => (1, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(direction))
    };

    public static string ToWireName(this Direction direction) => direction switch
    {
        Direction.Up => "UP",
        Direction.Down => "DOWN",
        Direction.Left => "LEFT",
        Direction.Right => "RIGHT",
        _ => throw new ArgumentOutOfRangeException(nameof(direction))
    };

    public static bool TryParseWireName(string value, out Direction direction)
    {
        switch (value)
        {
            case "UP": direction = Direction.Up; return true;
            case "DOWN": direction = Direction.Down; return true;
            case "LEFT": direction = Direction.Left; return true;
            case "RIGHT": direction = Direction.Right; return true;
            default: direction = default; return false;
        }
    }
}
