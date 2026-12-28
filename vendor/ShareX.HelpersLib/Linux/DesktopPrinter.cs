// Prints through CUPS by sending a PDF to lp.
#nullable enable

using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using MessageBox = ShareX.AvaloniaUI.MessageBox;
using MessageBoxButtons = ShareX.AvaloniaUI.MessageBoxButtons;
using MessageBoxIcon = ShareX.AvaloniaUI.MessageBoxIcon;

namespace ShareX.HelpersLib
{
    internal static class DesktopPrinter
    {
        /// <summary>Paper size in hundredths of an inch: Letter where it is customary, otherwise A4.</summary>
        public static Size PageSize => new[] { "US", "CA", "MX", "PH", "CL", "CO", "VE" }.Contains(GetRegion()) ? new Size(850, 1100) : new Size(827, 1169);

        public static bool Print(IEnumerable<SKBitmap> pages, PrintSettings settings)
        {
            string[] printers = DesktopIntegration.Run("lpstat", ["-e"]).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string printer = settings.DefaultPrinterOverride ?? "";

            if (printer.Length > 0 && !printers.Contains(printer))
            {
                MessageBox.Show(string.Format(Localization.Strings.PrintHelper_Invalid_printer_message, printer),
                    Localization.Strings.PrintHelper_Invalid_printer_name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                printer = "";
            }

            // There is no native print dialog here, so ask before using paper.
            if (settings.ShowPrintDialog)
            {
                string name = printer.Length > 0 ? printer : DesktopIntegration.Run("lpstat", ["-d"]).Output.Split(": ").Last().Trim();

                if (MessageBox.Show(name, Localization.Strings.PrintForm_LoadSettings_Print, MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question) != ShareX.AvaloniaUI.DialogResult.OK)
                {
                    return false;
                }
            }

            List<string> arguments = ["-t", "ShareX", "-o", "fit-to-page"];

            if (printer.Length > 0)
            {
                arguments.AddRange(["-d", printer]);
            }

            var result = DesktopIntegration.Run("lp", arguments.ToArray(), CreatePdf(pages), 60000);

            if (result.ExitCode != 0)
            {
                DebugHelper.WriteLine("Printing failed: " + result.Error.Trim());
                MessageBox.Show(result.Error.Trim(), "ShareX - " + Localization.Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            return true;
        }

        internal static byte[] CreatePdf(IEnumerable<SKBitmap> pages)
        {
            using MemoryStream stream = new();

            using (SKDocument document = SKDocument.CreatePdf(stream))
            {
                foreach (SKBitmap page in pages)
                {
                    using (page)
                    {
                        // Pages are rendered at 300 dpi and PDF units are 1/72 inch.
                        SKRect bounds = SKRect.Create(page.Width * 72f / 300, page.Height * 72f / 300);
                        SKCanvas canvas = document.BeginPage(bounds.Width, bounds.Height);
                        canvas.DrawBitmap(page, bounds);
                        document.EndPage();
                    }
                }

                document.Close();
            }

            return stream.ToArray();
        }

        private static string GetRegion()
        {
            try
            {
                return RegionInfo.CurrentRegion.TwoLetterISORegionName;
            }
            catch (ArgumentException)
            {
                return "";
            }
        }
    }
}
