using System.Net.Sockets;
using MiniArena.Shared.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.Client;

/// <summary>
/// Runs the receive loop and the keyboard loop as two independent tasks, so waiting for the network
/// never blocks input and waiting for a key never delays rendering of server updates.
/// </summary>
public sealed class GameClient
{
    private static readonly TimeSpan KeyPollInterval = TimeSpan.FromMilliseconds(15);
    private static readonly TimeSpan ClockRedrawInterval = TimeSpan.FromSeconds(1);

    private readonly ClientConfig _config;
    private readonly string _playerName;
    private readonly GameView _view = new();
    private readonly ConsoleRenderer _renderer;

    public GameClient(ClientConfig config, string playerName)
    {
        _config = config;
        _playerName = playerName;
        _renderer = new ConsoleRenderer(_view, $"{config.Host}:{config.Port}");
    }

    /// <summary>Returns a message describing why the session ended.</summary>
    public async Task<string> RunAsync()
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(_config.Host, _config.Port).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            tcp.Dispose();
            return $"Could not connect to {_config.Host}:{_config.Port}: {ex.Message}";
        }

        using var connection = new LineConnection(tcp);
        using var session = new CancellationTokenSource();

        // Only the input task writes to the connection after JOIN, so writes never interleave.
        await connection.WriteLineAsync(ClientMessages.Join(_playerName), session.Token).ConfigureAwait(false);
        await using IAsyncEnumerator<string> incoming = connection.ReadLinesAsync(session.Token).GetAsyncEnumerator(session.Token);

        string? joinFailure = await AwaitWelcomeAsync(incoming).ConfigureAwait(false);
        if (joinFailure is not null)
            return joinFailure;

        Console.Clear();
        Console.CursorVisible = false;
        _renderer.SetPrompt(string.Empty);

        Task<string> receive = ReceiveLoopAsync(incoming);
        Task<string> input = InputLoopAsync(connection, session.Token);

        Task<string> first = await Task.WhenAny(receive, input).ConfigureAwait(false);
        session.Cancel();
        string reason = await first.ConfigureAwait(false);
        await Task.WhenAll(receive, input).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
        Console.CursorVisible = true;
        return reason;
    }

    /// <summary>Returns null once WELCOME arrives, otherwise the reason the join failed.</summary>
    private async Task<string?> AwaitWelcomeAsync(IAsyncEnumerator<string> incoming)
    {
        try
        {
            if (!await incoming.MoveNextAsync().ConfigureAwait(false))
                return "Server closed the connection before accepting the join.";
        }
        catch (IOException ex)
        {
            return $"Connection lost: {ex.InnerException?.Message ?? ex.Message}";
        }

        string reply = incoming.Current;
        switch (reply)
        {
            case ErrorCodes.ServerFull:
                return "Server is full (4 players). Try again later.";
            case ErrorCodes.InvalidName:
                return $"The name '{_playerName}' is already in use. Choose another name.";
        }
        if (!reply.StartsWith(MessageTypes.Welcome + "|", StringComparison.Ordinal))
            return $"Unexpected reply to JOIN: {reply}";

        HandleServerMessage(reply);
        return null;
    }

    private async Task<string> ReceiveLoopAsync(IAsyncEnumerator<string> incoming)
    {
        try
        {
            while (await incoming.MoveNextAsync().ConfigureAwait(false))
            {
                HandleServerMessage(incoming.Current);
                _renderer.Render();
            }
            return "Server closed the connection.";
        }
        catch (OperationCanceledException)
        {
            return "Disconnected.";
        }
        catch (IOException ex)
        {
            return $"Connection lost: {ex.InnerException?.Message ?? ex.Message}";
        }
        catch (ProtocolException ex)
        {
            return $"Protocol error from server: {ex.Message}";
        }
    }

    private void HandleServerMessage(string line)
    {
        WireMessage message = WireMessage.Parse(line);
        if (message.IsError)
        {
            _view.AddLog(message.Type switch
            {
                ErrorCodes.InvalidMove => "Move rejected: edge of the arena.",
                ErrorCodes.ItemTaken => "Too slow: that power-up was already taken.",
                _ => $"[server] {message.Type}"
            });
            return;
        }

        switch (message.Type)
        {
            case MessageTypes.Welcome when message.TryGetFields(3, out string[] f)
                                          && int.TryParse(f[0], out int id):
                _view.SetSelf(id);
                _view.AddLog($"Joined as #{id} at ({f[1]},{f[2]}).");
                break;
            case MessageTypes.Position when message.TryGetFields(4, out string[] f)
                                           && int.TryParse(f[0], out int id)
                                           && int.TryParse(f[2], out int x)
                                           && int.TryParse(f[3], out int y):
                _view.SetPosition(id, f[1], x, y);
                break;
            case MessageTypes.Score when message.TryGetFields(2, out string[] f)
                                        && int.TryParse(f[0], out int id)
                                        && int.TryParse(f[1], out int score):
                _view.SetScore(id, score);
                break;
            case MessageTypes.Item when message.TryGetFields(3, out string[] f)
                                       && int.TryParse(f[0], out int itemId)
                                       && int.TryParse(f[1], out int x)
                                       && int.TryParse(f[2], out int y):
                _view.AddItem(new ItemView(itemId, x, y));
                break;
            case MessageTypes.Taken when message.TryGetFields(2, out string[] f)
                                        && int.TryParse(f[0], out int itemId)
                                        && int.TryParse(f[1], out int playerId):
                _view.RemoveItem(itemId);
                _view.AddLog($"{_view.NameOf(playerId) ?? $"#{playerId}"} collected power-up {itemId}.");
                break;
            case MessageTypes.Match when int.TryParse(message.Body, out int seconds):
                _view.SetMatchRemaining(seconds);
                _view.AddLog($"Match running: {seconds}s.");
                break;
            case MessageTypes.GameOver:
                _view.AddLog(message.Body == GameRules.DrawResult
                    ? "GAME OVER: draw. A new match starts now."
                    : $"GAME OVER: {message.Body} wins! A new match starts now.");
                break;
            case MessageTypes.Left when message.TryGetFields(2, out string[] f)
                                       && int.TryParse(f[0], out int id):
                _view.RemovePlayer(id);
                _view.AddLog($"{f[1]} left the game.");
                break;
            case MessageTypes.Chat when message.TryGetFields(3, out string[] f):
                _view.AddLog($"{f[1]}: {f[2]}");
                break;
            default:
                _view.AddLog($"[ignored] {line}");
                break;
        }
    }

    private async Task<string> InputLoopAsync(LineConnection connection, CancellationToken token)
    {
        string? chatDraft = null;
        DateTime nextClockRedraw = DateTime.UtcNow;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!Console.KeyAvailable)
                {
                    if (DateTime.UtcNow >= nextClockRedraw)
                    {
                        _renderer.Render();
                        nextClockRedraw = DateTime.UtcNow + ClockRedrawInterval;
                    }
                    await Task.Delay(KeyPollInterval, token).ConfigureAwait(false);
                    continue;
                }

                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                if (chatDraft is not null)
                {
                    chatDraft = await HandleChatKeyAsync(connection, key, chatDraft, token).ConfigureAwait(false);
                    continue;
                }

                switch (key.Key)
                {
                    case ConsoleKey.UpArrow:
                        await connection.WriteLineAsync(ClientMessages.Move(Direction.Up), token).ConfigureAwait(false);
                        break;
                    case ConsoleKey.DownArrow:
                        await connection.WriteLineAsync(ClientMessages.Move(Direction.Down), token).ConfigureAwait(false);
                        break;
                    case ConsoleKey.LeftArrow:
                        await connection.WriteLineAsync(ClientMessages.Move(Direction.Left), token).ConfigureAwait(false);
                        break;
                    case ConsoleKey.RightArrow:
                        await connection.WriteLineAsync(ClientMessages.Move(Direction.Right), token).ConfigureAwait(false);
                        break;
                    case ConsoleKey.Enter:
                        chatDraft = string.Empty;
                        _renderer.SetPrompt("chat> ");
                        break;
                    case ConsoleKey.Escape:
                        await connection.WriteLineAsync(ClientMessages.Quit(), token).ConfigureAwait(false);
                        return "You left the game.";
                }
            }
            return "Disconnected.";
        }
        catch (OperationCanceledException)
        {
            return "Disconnected.";
        }
        catch (IOException ex)
        {
            return $"Connection lost: {ex.InnerException?.Message ?? ex.Message}";
        }
    }

    /// <summary>Edits the chat draft. Returns null when chat mode ends.</summary>
    private async Task<string?> HandleChatKeyAsync(LineConnection connection, ConsoleKeyInfo key, string draft, CancellationToken token)
    {
        switch (key.Key)
        {
            case ConsoleKey.Enter:
                if (TextSanitizer.CleanChat(draft).Length > 0)
                    await connection.WriteLineAsync(ClientMessages.Chat(draft), token).ConfigureAwait(false);
                _renderer.SetPrompt(string.Empty);
                return null;
            case ConsoleKey.Escape:
                _renderer.SetPrompt(string.Empty);
                return null;
            case ConsoleKey.Backspace:
                draft = draft.Length > 0 ? draft[..^1] : draft;
                break;
            default:
                if (!char.IsControl(key.KeyChar) && draft.Length < GameRules.MaxChatLength)
                    draft += key.KeyChar;
                break;
        }
        _renderer.SetPrompt("chat> " + draft);
        return draft;
    }
}
