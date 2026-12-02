// A notification row in the panel shows the whole message: it grows by one line for each line the message wraps to
// (up to RowLines), and the panel grows with it.

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.CompilerServices;

namespace MacDock
{
    sealed partial class IslandForm
    {
        const int RowLines = 6;
        const float RowPanelW = 420; // the panel's width (targetW)

        sealed class RowText { public string Sub; public Font Font; public int Lines; public float Line; }
        readonly ConditionalWeakTable<NotificationInfo, RowText> rowTexts = new ConditionalWeakTable<NotificationInfo, RowText>();

        RowText RowWrap(NotificationInfo n)
        {
            return rowTexts.GetValue(n, x =>
            {
                var t = new RowText { Lines = 1 };
                if (string.IsNullOrEmpty(x.Body) || NotifPhotos.IsPhotoOnly(x)) return t;
                t.Sub = Typography.Safe(x.App + ": " + x.Body).Replace("\r", "").Trim();
                t.Font = Typography.FontFor(nameFont, t.Sub.Replace('\n', ' '));
                float tx = IslandTheme.CardInset + 10 + 30 * Ds + 10, end = RowPanelW - IslandTheme.CardInset - 10 - (x.Image != null ? 30 * Ds + 8 : 0);
                using (var bmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
                {
                    IslandCfg.TextDpi(bmp);
                    using (Graphics g = Graphics.FromImage(bmp))
                    using (var wrap = new StringFormat(StringFormat.GenericTypographic))
                    {
                        Typography.Prepare(g);
                        t.Line = (float)Math.Ceiling(t.Font.GetHeight(g));
                        // Wraps at the one-line row's width (beside the time) to decide whether the row has to grow at all.
                        float one = g.MeasureString(t.Sub, t.Font, new SizeF(end - 70 * Ds - tx, t.Line * (RowLines + 1)), wrap).Height;
                        if (one < t.Line * 1.5f) return t;
                        float h = g.MeasureString(t.Sub, t.Font, new SizeF(end - tx, t.Line * (RowLines + 1)), wrap).Height;
                        t.Lines = Math.Max(2, Math.Min(RowLines, (int)Math.Round(h / t.Line)));
                    }
                }
                return t;
            });
        }

        // The row's height, including the gap under it.
        int RowHeight(NotificationInfo n)
        {
            RowText t = RowWrap(n);
            return RowH + (t.Lines < 2 ? 0 : (int)Math.Ceiling((t.Lines - 1) * t.Line));
        }

        // What the wrapped rows add to the panel's height (only while the rows are what it shows).
        int RowsExtra()
        {
            if (cardTab != null && CurrentTab == cardTab) return 0;
            if (shelfTab || focusTab || clipTab || (appsTab && AppsTabOn)) return 0;
            return FitRows(NotifRows()).Sum(n => RowHeight(n) - RowH);
        }
    }
}
