using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Testsurfer;

/// <summary>The keyboard of a page. Keys go to the focused element.</summary>
internal sealed class Keyboard : IKeyboard
{
    readonly Page _page;

    internal Keyboard(Page page)
    {
        _page = page;
    }

    /// <summary>Press a key or chord on the focused element: <c>Enter</c>, <c>Shift+Tab</c>, <c>ControlOrMeta+a</c>.</summary>
    public async Task PressAsync(string key) => await _page.EngineCallAsync($"E.key({Serialize.Quote(key)})").ConfigureAwait(false);

    public async Task DownAsync(string key) => await _page.EngineCallAsync($"E.key({Serialize.Quote(key)},'down')").ConfigureAwait(false);

    public async Task UpAsync(string key) => await _page.EngineCallAsync($"E.key({Serialize.Quote(key)},'up')").ConfigureAwait(false);

    /// <summary>Type <paramref name="text"/> with trusted per-character key events.</summary>
    public Task TypeAsync(string text) => _page.TypeTrustedAsync(text);

    /// <summary>Insert <paramref name="text"/> as an input event, without key events.</summary>
    public async Task InsertTextAsync(string text) => await _page.EngineCallAsync($"E.insertText({Serialize.Quote(text)})").ConfigureAwait(false);
}

/// <summary>The mouse of a page. Coordinates are CSS pixels in the viewport; input is native and trusted.</summary>
internal sealed class Mouse : IMouse
{
    readonly Page _page;
    readonly object _lock = new();
    (double X, double Y) _at;
    (double X, double Y)? _pressedAt;

    internal Mouse(Page page)
    {
        _page = page;
    }

    /// <summary>Move the pointer. While a button is down, the move is part of the drag <c>UpAsync</c> makes.</summary>
    public Task MoveAsync(float x, float y)
    {
        bool pressed;
        lock (_lock)
        {
            _at = (x, y);
            pressed = _pressedAt != null;
        }
        return pressed ? Task.CompletedTask : _page.MouseMoveAsync(x, y);
    }

    /// <summary>Click at (x, y).</summary>
    public Task ClickAsync(float x, float y, MouseClickOptions? options = null)
    {
        lock (_lock)
        {
            _at = (x, y);
        }
        return _page.ClickAtAsync(x, y, options?.Button ?? MouseButton.Left, options?.ClickCount ?? 1);
    }

    public Task DblClickAsync(float x, float y, MouseClickOptions? options = null) =>
        ClickAsync(x, y, new MouseClickOptions { Button = options?.Button, ClickCount = 2 });

    /// <summary>Press the button where the pointer is.</summary>
    public Task DownAsync()
    {
        lock (_lock)
        {
            _pressedAt = _at;
        }
        return Task.CompletedTask;
    }

    /// <summary>Release it: a click where it was pressed, or a drag to where the pointer is now.</summary>
    public Task UpAsync()
    {
        (double X, double Y)? from;
        (double X, double Y) at;
        lock (_lock)
        {
            from = _pressedAt;
            at = _at;
            _pressedAt = null;
        }
        if (from is not { } f)
        {
            return Task.CompletedTask;
        }
        return f == at ? _page.ClickAtAsync(at.X, at.Y, MouseButton.Left, 1) : _page.MouseDragAsync(f, at);
    }

    /// <summary>Scroll by (deltaX, deltaY) where the pointer is, with native wheel input.</summary>
    public async Task WheelAsync(float deltaX, float deltaY)
    {
        (double X, double Y) at;
        lock (_lock)
        {
            at = _at;
        }
        var id = await _page.EnsureOpenAsync().ConfigureAwait(false);
        var req = new WireRequest("vs_wheel")
            .Arg(id)
            .Arg(Fmt.Num(at.X))
            .Arg(Fmt.Num(at.Y))
            .Arg(Fmt.Num(deltaX))
            .Arg(Fmt.Num(deltaY))
            .Flag("css")
            .Flag("session", _page.SessionId)
            .Flag("mode", EnumWire.Mode(_page.InputModeValue));
        await _page.Wire.CallAsync(req).ConfigureAwait(false);
        // Let the page see the scroll before the next call reads it.
        try
        {
            await _page.EvaluateAsync<JsonNode?>("() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => done(0))))").ConfigureAwait(false);
        }
        catch (TestsurferException)
        {
        }
        await Task.Yield();
    }
}

internal sealed partial class Page
{
    /// <summary>Move the pointer to (x, y) in CSS pixels with trusted input.</summary>
    internal async Task MouseMoveAsync(double x, double y)
    {
        var id = await EnsureOpenAsync().ConfigureAwait(false);
        var req = new WireRequest("vs_move_to")
            .Arg(id)
            .Arg(Fmt.Coord(x))
            .Arg(Fmt.Coord(y))
            .Flag("css")
            .Flag("session", SessionId)
            .Flag("mode", EnumWire.Mode(InputModeValue));
        await Wire.CallAsync(req).ConfigureAwait(false);
    }

    /// <summary>Press at <paramref name="from"/>, move along a path, release at <paramref name="to"/>.</summary>
    internal async Task MouseDragAsync((double X, double Y) from, (double X, double Y) to)
    {
        var id = await EnsureOpenAsync().ConfigureAwait(false);
        var token = Token;
        var req = new WireRequest("vs_drag")
            .Arg(id)
            .Arg(Fmt.Coord(from.X))
            .Arg(Fmt.Coord(from.Y))
            .Arg(Fmt.Coord(to.X))
            .Arg(Fmt.Coord(to.Y))
            .Flag("css")
            .Flag("session", SessionId)
            .Flag("token", token.Length == 0 ? "0" : token)
            .Flag("mode", EnumWire.Mode(InputModeValue));
        var resp = await Wire.CallAsync(req).ConfigureAwait(false);
        Token = resp.Token;
    }

    /// <summary>Type <paramref name="text"/> into the focused element with trusted key events.</summary>
    internal async Task TypeTrustedAsync(string text)
    {
        var id = await EnsureOpenAsync().ConfigureAwait(false);
        var req = new WireRequest("vs_type").Arg(id).Arg(text).Flag("session", SessionId).Flag("mode", EnumWire.Mode(InputModeValue));
        await Wire.CallAsync(req).ConfigureAwait(false);
    }

    /// <summary>A trusted native click at (x, y) in CSS pixels.</summary>
    internal async Task ClickAtAsync(double x, double y, MouseButton button, int count)
    {
        var id = await EnsureOpenAsync().ConfigureAwait(false);
        var token = Token;
        var req = new WireRequest("vs_click_at")
            .Arg(id)
            .Arg(Fmt.Coord(x))
            .Arg(Fmt.Coord(y))
            .Flag("css")
            .Flag("session", SessionId)
            .Flag("token", token.Length == 0 ? "0" : token)
            .Flag("mode", EnumWire.Mode(InputModeValue));
        switch (button)
        {
            case MouseButton.Right:
                req.Flag("button", "right");
                break;
            case MouseButton.Middle:
                req.Flag("button", "middle");
                break;
        }
        if (count > 1)
        {
            req.Flag("count", Math.Min(count, 3).ToString());
        }
        var resp = await Wire.CallAsync(req).ConfigureAwait(false);
        Token = resp.Token;
    }
}
