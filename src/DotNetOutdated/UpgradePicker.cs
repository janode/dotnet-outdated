using DotNetOutdated.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;

#nullable enable

namespace DotNetOutdated
{
   /// <summary>
   /// Lets the user choose the version of each outdated package from a table, for <see cref="UpgradeType.Interactive"/>.
   /// </summary>
   /// <remarks>
   /// The text is ASCII only: on Windows the console often has an OEM code page, where a character it lacks is
   /// written as another one, or as a control character (a bullet can sound the bell).
   /// </remarks>
   internal sealed class UpgradePicker
   {
      private const string Title = "Choose a version for each package. Nothing is upgraded until you press Enter.";
      private const string Keys = "Up/Down: package  Left/Right: version  C/M/L: all  Enter: upgrade  Esc: cancel";
      private const int MinimumNameWidth = 12;

      // Every line of a frame but the rows: the title, the header, the focused package's projects and the keys, with
      // blank lines between.
      private const int FixedLines = 7;

      private static readonly string[] Headers = ["Current", "Minor", "Latest"];

      private readonly IInteractiveConsole _console;
      private readonly UpgradeChoices _choices;
      private readonly int[] _versionWidths;

      private int _firstRow;

      // Where the last frame starts and the window size it was drawn for, or null before the first.
      private (int Top, int Width, int Height)? _frame;

      private UpgradePicker(IInteractiveConsole console, UpgradeChoices choices)
      {
         _console = console;
         _choices = choices;
         _versionWidths = Headers
            .Select((header, column) => choices.Rows
               .Select(row => Cell(row, column).Length)
               .Append(header.Length)
               .Max() + 2)
            .ToArray();
      }

      /// <summary>Asks for the version of each of <paramref name="packages"/>.</summary>
      /// <returns>
      /// Every package, in the order given, with the version chosen for it as its latest version, which is its resolved
      /// version when it is to stay as it is; none when the user cancels.
      /// </returns>
      public static IReadOnlyList<ConsolidatedPackage> Choose(IInteractiveConsole console, IReadOnlyList<ConsolidatedPackage> packages)
      {
         ArgumentNullException.ThrowIfNull(console);
         ArgumentNullException.ThrowIfNull(packages);

         var choices = new UpgradeChoices(packages);
         var picker = new UpgradePicker(console, choices);

         using (console.StartReadingKeys())
         {
            ChoiceState state;
            do
            {
               picker.Draw();
               state = choices.Press(console.ReadKey());
            }
            while (state == ChoiceState.Choosing);

            return state == ChoiceState.Confirmed
               ? [.. packages.Select(package => choices.Rows.Single(row => row.Package == package).ChosenPackage)]
               : [];
         }
      }

      // Draws the table over the last one. After the window was resized the last one may have been wrapped differently,
      // so its place isn't known, and a new one is drawn below it.
      private void Draw()
      {
         int width = _console.WindowWidth;
         int height = _console.WindowHeight;
         if (_frame is { } last && last.Width == width && last.Height == height)
         {
            _console.MoveToLine(last.Top);
         }

         // The line below the frame, which the cursor ends up on, has to fit as well.
         int rowCount = Math.Clamp(height - FixedLines - 1, 1, _choices.Rows.Count);
         _firstRow = Math.Clamp(_firstRow, Math.Max(0, _choices.Focused - rowCount + 1), _choices.Focused);
         _firstRow = Math.Min(_firstRow, _choices.Rows.Count - rowCount);

         // A line that fills the window wraps in some terminals.
         int lineWidth = Math.Max(width - 1, 1);
         int longestName = _choices.Rows.Max(row => row.Package.Description.Length) + 2;
         int nameWidth = Math.Min(longestName, Math.Max(MinimumNameWidth, lineWidth - 2 - _versionWidths.Sum()));

         WriteLine(lineWidth, (Title, null));
         WriteLine(lineWidth);
         WriteLine(lineWidth, [("  " + "Package".PadRight(nameWidth), null), .. Headers.Select((header, column) => (header.PadRight(_versionWidths[column]), (ConsoleColor?)null))]);
         for (int index = _firstRow; index < _firstRow + rowCount; index++)
         {
            WriteRow(lineWidth, nameWidth, _choices.Rows[index], focused: index == _choices.Focused);
         }

         var projects = _choices.Rows[_choices.Focused].Package.Projects.Select(project => project.Description);
         WriteLine(lineWidth);
         WriteLine(lineWidth, ($"{_choices.Focused + 1} of {_choices.Rows.Count}, used by {string.Join(", ", projects)}", null));
         WriteLine(lineWidth);
         WriteLine(lineWidth, (Keys, null));

         // Found from where the cursor ended up, as drawing at the bottom of the window scrolls it.
         _frame = (Math.Max(0, _console.CursorTop - FixedLines - rowCount), width, height);
      }

      private void WriteRow(int lineWidth, int nameWidth, UpgradeChoices.Row row, bool focused)
      {
         string name = row.Package.Description;
         if (name.Length > nameWidth - 2)
         {
            name = name[..(nameWidth - 5)] + "...";
         }

         var segments = new List<(string, ConsoleColor?)>
         {
            (focused ? "> " : "  ", null),
            (name.PadRight(nameWidth), focused ? Constants.ReportingColors.PackageName : null),
         };

         for (int column = 0; column < Headers.Length; column++)
         {
            segments.Add((
               Cell(row, column).PadRight(_versionWidths[column]),
               column == UpgradeChoices.Current || row.Versions[column] is null
                  ? null
                  : Program.GetUpgradeSeverityColor(OutdatedDependency.GetUpgradeSeverity(row.Package.ResolvedVersion, row.Versions[column]))));
         }

         WriteLine(lineWidth, [.. segments]);
      }

      private static string Cell(UpgradeChoices.Row row, int column) =>
         row.Versions[column] is { } version ? $"{(row.Chosen == column ? "(*)" : "( )")} {version}" : string.Empty;

      // Writes a line cut off at the width, and padded to it to cover what the last frame had there.
      private void WriteLine(int width, params (string Text, ConsoleColor? Color)[] segments)
      {
         foreach (var (text, color) in segments)
         {
            string visible = text[..Math.Min(text.Length, width)];
            width -= visible.Length;

            if (color is { } value)
            {
               _console.Write(visible, value);
            }
            else
            {
               _console.Write(visible);
            }
         }

         _console.WriteLine(new string(' ', width));
      }
   }
}
