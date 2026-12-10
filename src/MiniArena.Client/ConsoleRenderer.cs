using System.Text;
using MiniArena.Shared.Game;

namespace MiniArena.Client;

/// <summary>Redraws the whole screen in place. Calls from the receive and input tasks are serialised.</summary>
public sealed class ConsoleRenderer
{
    private const int SidePanelColumn = GameRules.GridSize * 2 + 4;

    private readonly object _consoleGate = new();
    private readonly GameView _view;
    private string _serverLabel;
    private string _prompt = string.Empty;
    private int _lastHeight;

    public ConsoleRenderer(GameView view, string serverLabel)
    {
        _view = view;
        _serverLabel = serverLabel;
    }

    public void SetServer(string label)
    {
        lock (_consoleGate)
            _serverLabel = label;
    }

    public void SetPrompt(string prompt)
    {
        lock (_consoleGate)
            _prompt = prompt;
        Render();
    }

    public void Render()
    {
        GameView.Snapshot snapshot = _view.TakeSnapshot();
        var lines = new List<string>
        {
            $"Mini Arena  |  server {_serverLabel}  |  time left: {FormatTime(snapshot.SecondsLeft)}  |  you: {DescribeSelf(snapshot)}",
            "+" + new string('-', GameRules.GridSize * 2) + "+"
        };

        string[] panel = BuildPlayerPanel(snapshot);
        for (int y = 0; y < GameRules.GridSize; y++)
        {
            var row = new StringBuilder("|");
            for (int x = 0; x < GameRules.GridSize; x++)
                row.Append(CellGlyph(snapshot, x, y)).Append(' ');
            row.Append('|');
            if (y < panel.Length)
                row.Append(' ', SidePanelColumn - row.Length).Append(panel[y]);
            lines.Add(row.ToString());
        }

        lines.Add("+" + new string('-', GameRules.GridSize * 2) + "+");
        lines.AddRange(snapshot.Log);

        lock (_consoleGate)
        {
            lines.Add(string.Empty);
            lines.Add(_prompt);
            Draw(lines);
        }
    }

    private void Draw(List<string> lines)
    {
        try
        {
            int width = Math.Max(Console.WindowWidth - 1, 1);
            Console.SetCursorPosition(0, 0);
            var frame = new StringBuilder();
            foreach (string line in lines)
                frame.Append(Fit(line, width)).Append('\n');
            for (int i = lines.Count; i < _lastHeight; i++)
                frame.Append(new string(' ', width)).Append('\n');
            Console.Write(frame.ToString());
            _lastHeight = lines.Count;
        }
        catch (IOException)
        {
            // Resizing the terminal mid-draw can throw; the next update redraws everything.
        }
        catch (ArgumentOutOfRangeException)
        {
        }
    }

    private static string Fit(string line, int width) =>
        line.Length >= width ? line[..width] : line.PadRight(width);

    private static string FormatTime(int? seconds) =>
        seconds is null ? "--:--" : $"{seconds.Value / 60}:{seconds.Value % 60:D2}";

    private static string DescribeSelf(GameView.Snapshot snapshot)
    {
        PlayerView? self = snapshot.Players.FirstOrDefault(p => p.Id == snapshot.SelfId);
        return self is null ? "not joined" : $"{self.Name} (#{self.Id}) at ({self.X},{self.Y}), score {self.Score}";
    }

    private static char CellGlyph(GameView.Snapshot snapshot, int x, int y)
    {
        PlayerView? occupant = snapshot.Players.FirstOrDefault(p => p.X == x && p.Y == y);
        if (occupant is null)
            return snapshot.Items.Any(i => i.X == x && i.Y == y) ? '*' : '.';
        return occupant.Id == snapshot.SelfId ? '@' : char.ToUpperInvariant(occupant.Name[0]);
    }

    private static string[] BuildPlayerPanel(GameView.Snapshot snapshot)
    {
        var panel = new List<string> { "Players", "-------" };
        foreach (PlayerView player in snapshot.Players)
        {
            string marker = player.Id == snapshot.SelfId ? "@" : char.ToUpperInvariant(player.Name[0]).ToString();
            panel.Add($"{marker} #{player.Id} {player.Name,-16} ({player.X,2},{player.Y,2})  score {player.Score}");
        }
        panel.Add(string.Empty);
        panel.Add($"* power-up ({snapshot.Items.Length} on the grid)");
        panel.Add(string.Empty);
        panel.Add("Arrows: move   Enter: chat");
        panel.Add("Esc: quit");
        return panel.ToArray();
    }
}
