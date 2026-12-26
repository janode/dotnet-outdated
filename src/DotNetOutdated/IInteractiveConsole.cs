using System;

namespace DotNetOutdated
{
   /// <summary>
   /// A console that can read single keys and move the cursor, which choosing upgrades interactively needs.
   /// </summary>
   internal interface IInteractiveConsole : IConsole
   {
      /// <summary>Whether a user is at the console: neither its input nor its output is redirected.</summary>
      bool IsTerminal { get; }

      int WindowWidth { get; }

      int WindowHeight { get; }

      /// <summary>The line the cursor is on.</summary>
      int CursorTop { get; }

      /// <summary>Moves the cursor to the start of a line.</summary>
      void MoveToLine(int top);

      /// <summary>Hides the cursor and has <see cref="ReadKey"/> return Ctrl+C as a key, until disposed.</summary>
      IDisposable StartReadingKeys();

      /// <summary>Waits for a key, without showing it.</summary>
      ConsoleKeyInfo ReadKey();
   }
}
