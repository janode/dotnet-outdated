using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DotNetOutdated.Tests;

/// <summary>
/// A terminal with a screen of a given size, which wraps and scrolls what is written to it as a real one does, and a
/// user who presses the given keys.
/// </summary>
internal sealed class FakeTerminal : IInteractiveConsole
{
    private readonly Queue<(ConsoleKeyInfo Key, Action Before)> _keys = new();
    private readonly List<string> _scrolledOff = [];
    private List<StringBuilder> _screen;
    private int _left;

    public FakeTerminal(int width = 100, int height = 30)
    {
        WindowWidth = width;
        WindowHeight = height;
        _screen = [.. Enumerable.Range(0, height).Select(_ => new StringBuilder())];
        Out = new Writer(this);
    }

    /// <summary>The lines on the screen, without the blank ones at the end.</summary>
    public string[] Screen => Lines(_screen.Select(line => line.ToString()));

    /// <summary>The lines written, including those that scrolled off the screen.</summary>
    public string[] Transcript => Lines(_scrolledOff.Concat(_screen.Select(line => line.ToString())));

    /// <summary>Whether keys are being read, which hides the cursor and stops Ctrl+C from ending the process.</summary>
    public bool IsReadingKeys { get; private set; }

    public bool IsTerminal { get; init; } = true;

    public int WindowWidth { get; private set; }

    public int WindowHeight { get; private set; }

    public int CursorTop { get; private set; }

    public TextWriter Out { get; }

    public TextWriter Error => Out;

    public TextReader In => throw new NotSupportedException();

    public ConsoleColor ForegroundColor { get; set; } = ConsoleColor.Gray;

    public ConsoleColor BackgroundColor { get; set; } = ConsoleColor.Black;

    public void ResetColor()
    {
    }

    public FakeTerminal Press(params ConsoleKey[] keys)
    {
        foreach (var key in keys)
        {
            Press(new ConsoleKeyInfo('\0', key, shift: false, alt: false, control: false));
        }

        return this;
    }

    /// <param name="key">The key.</param>
    /// <param name="before">What happens while the key is waited for.</param>
    public FakeTerminal Press(ConsoleKeyInfo key, Action before = null)
    {
        _keys.Enqueue((key, before));
        return this;
    }

    public ConsoleKeyInfo ReadKey()
    {
        if (!IsReadingKeys)
        {
            throw new InvalidOperationException("Ctrl+C would end the process here.");
        }

        var (key, before) = _keys.Dequeue();
        before?.Invoke();
        return key;
    }

    public IDisposable StartReadingKeys()
    {
        IsReadingKeys = true;
        return new KeyReading(this);
    }

    public void MoveToLine(int top)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(top, WindowHeight);
        (CursorTop, _left) = (top, 0);
    }

    public void Resize(int width, int height)
    {
        (WindowWidth, WindowHeight) = (width, height);
        while (_screen.Count < height)
        {
            _screen.Add(new StringBuilder());
        }

        while (_screen.Count > height)
        {
            ScrollUp();
        }
    }

    private void ScrollUp()
    {
        _scrolledOff.Add(_screen[0].ToString());
        _screen.RemoveAt(0);
        CursorTop = Math.Max(0, CursorTop - 1);
    }

    private void NewLine()
    {
        _left = 0;
        CursorTop++;
        if (CursorTop == WindowHeight)
        {
            ScrollUp();
            _screen.Add(new StringBuilder());
        }
    }

    private void Write(char value)
    {
        if (value == '\n')
        {
            NewLine();
            return;
        }

        var line = _screen[CursorTop];
        line.Append(' ', Math.Max(0, _left + 1 - line.Length));
        line[_left] = value;
        _left++;
        if (_left == WindowWidth)
        {
            NewLine();
        }
    }

    private static string[] Lines(IEnumerable<string> lines) =>
        string.Join('\n', lines.Select(line => line.TrimEnd())).TrimEnd('\n').Split('\n');

    private sealed class KeyReading(FakeTerminal terminal) : IDisposable
    {
        public void Dispose() => terminal.IsReadingKeys = false;
    }

    private sealed class Writer : TextWriter
    {
        private readonly FakeTerminal _terminal;

        public Writer(FakeTerminal terminal)
        {
            _terminal = terminal;
            NewLine = "\n";
        }

        public override Encoding Encoding => Encoding.ASCII;

        public override void Write(char value) => _terminal.Write(value);
    }
}
