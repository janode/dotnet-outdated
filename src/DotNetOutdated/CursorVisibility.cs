using System;

namespace DotNetOutdated
{
   /// <summary>
   /// Shows or hides the cursor of <see cref="Console"/>, then restores it when disposed.
   /// </summary>
   internal sealed class CursorVisibility : IDisposable
   {
      private readonly bool _original = true;

      public CursorVisibility(bool visible)
      {
         try
         {
#pragma warning disable CA1416 // Reading CursorVisible is Windows-only; elsewhere it throws and the cursor is assumed visible.
            _original = Console.CursorVisible;
#pragma warning restore CA1416
         }
         catch (Exception e) when (e is PlatformNotSupportedException or System.IO.IOException)
         {
         }

         TrySetVisible(visible);
      }

      public void Dispose() => TrySetVisible(_original);

      private static void TrySetVisible(bool visible)
      {
         try
         {
            Console.CursorVisible = visible;
         }
         catch (Exception e) when (e is PlatformNotSupportedException or System.IO.IOException)
         {
            // Output is redirected, or the platform does not support it.
         }
      }
   }
}
