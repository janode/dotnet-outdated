using System;
using System.IO;

namespace DotNetOutdated
{
   /// <summary>
   /// The process's own console, <see cref="System.Console"/>.
   /// </summary>
   public sealed class PhysicalConsole : IInteractiveConsole
   {
      public static IConsole Singleton { get; } = new PhysicalConsole();

      private PhysicalConsole()
      {
      }

      public TextWriter Out => Console.Out;

      public TextWriter Error => Console.Error;

      public TextReader In => Console.In;

      public ConsoleColor ForegroundColor
      {
         get => Console.ForegroundColor;
         set => Console.ForegroundColor = value;
      }

      public ConsoleColor BackgroundColor
      {
         get => Console.BackgroundColor;
         set => Console.BackgroundColor = value;
      }

      public bool IsTerminal => !Console.IsInputRedirected && !Console.IsOutputRedirected;

      public int WindowWidth => Console.WindowWidth;

      public int WindowHeight => Console.WindowHeight;

      public int CursorTop => Console.CursorTop;

      public void ResetColor() => Console.ResetColor();

      public void MoveToLine(int top) => Console.SetCursorPosition(0, top);

      public IDisposable StartReadingKeys() => new KeyReading();

      public ConsoleKeyInfo ReadKey() => Console.ReadKey(intercept: true);

      private sealed class KeyReading : IDisposable
      {
         private readonly bool _treatControlCAsInput = Console.TreatControlCAsInput;
         private readonly CursorVisibility _cursor = new(visible: false);

         public KeyReading() => Console.TreatControlCAsInput = true;

         public void Dispose()
         {
            Console.TreatControlCAsInput = _treatControlCAsInput;
            _cursor.Dispose();
         }
      }
   }
}
