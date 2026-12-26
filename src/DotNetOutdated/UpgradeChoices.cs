using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.Linq;

#nullable enable

namespace DotNetOutdated
{
   /// <summary>What a key pressed in <see cref="UpgradeChoices"/> means for the whole choice.</summary>
   internal enum ChoiceState
   {
      Choosing,
      Confirmed,
      Cancelled,
   }

   /// <summary>
   /// The version chosen for each outdated package, and how keys change it. Every package starts at its current
   /// version, so nothing is upgraded unless it is chosen.
   /// </summary>
   internal sealed class UpgradeChoices(IEnumerable<ConsolidatedPackage> packages)
   {
      // The columns, from the smallest change to the largest.
      public const int Current = 0;
      public const int Minor = 1;
      public const int Latest = 2;

      public IReadOnlyList<Row> Rows { get; } = packages
         .OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase)
         .ThenBy(package => package.ResolvedVersion)
         .ThenBy(package => package.LatestVersion)
         .Select(package => new Row(package))
         .ToList();

      /// <summary>The index of the row the arrow keys act on.</summary>
      public int Focused { get; private set; }

      public ChoiceState Press(ConsoleKeyInfo key)
      {
         switch (key.Key)
         {
            case ConsoleKey.Enter:
               return ChoiceState.Confirmed;
            case ConsoleKey.Escape:
            case ConsoleKey.C when key.Modifiers.HasFlag(ConsoleModifiers.Control):
               return ChoiceState.Cancelled;
            case ConsoleKey.UpArrow:
               Focused = Math.Max(Focused - 1, 0);
               break;
            case ConsoleKey.DownArrow:
               Focused = Math.Min(Focused + 1, Rows.Count - 1);
               break;
            case ConsoleKey.LeftArrow:
               Rows[Focused].ChooseSmaller();
               break;
            case ConsoleKey.RightArrow:
               Rows[Focused].ChooseLarger();
               break;
            case ConsoleKey.C:
               ChooseAll(Current);
               break;
            case ConsoleKey.M:
               ChooseAll(Minor);
               break;
            case ConsoleKey.L:
               ChooseAll(Latest);
               break;
         }

         return ChoiceState.Choosing;
      }

      private void ChooseAll(int column)
      {
         foreach (var row in Rows)
         {
            row.ChooseUpTo(column);
         }
      }

      /// <summary>A package and the versions it can be given.</summary>
      internal sealed class Row
      {
         public Row(ConsolidatedPackage package)
         {
            Package = package;

            // As in yarn, a latest version within the current major is only offered once, as the minor one.
            var minor = package.LatestVersionInMajor > package.ResolvedVersion ? package.LatestVersionInMajor : null;
            Versions = [package.ResolvedVersion, minor, package.LatestVersion == minor ? null : package.LatestVersion];
         }

         public ConsolidatedPackage Package { get; }

         /// <summary>The version in each column; <see langword="null"/> where the package has none to offer.</summary>
         public IReadOnlyList<NuGetVersion?> Versions { get; }

         /// <summary>The column of the chosen version.</summary>
         public int Chosen { get; private set; }

         /// <summary>The package, to be upgraded to the chosen version (its resolved version to leave it as it is).</summary>
         public ConsolidatedPackage ChosenPackage => Package.WithLatestVersion(Versions[Chosen]!);

         public void ChooseSmaller() => ChooseUpTo(Math.Max(Chosen - 1, Current));

         public void ChooseLarger()
         {
            for (int column = Chosen + 1; column < Versions.Count; column++)
            {
               if (Versions[column] is not null)
               {
                  Chosen = column;
                  return;
               }
            }
         }

         /// <summary>Chooses the largest change offered that is no larger than <paramref name="column"/>'s.</summary>
         public void ChooseUpTo(int column)
         {
            while (column > Current && Versions[column] is null)
            {
               column--;
            }

            Chosen = column;
         }
      }
   }
}
