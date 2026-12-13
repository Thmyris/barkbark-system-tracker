// The overview page: dense panels in a monospace font, one column per subject (system, graphics,
// storage, network) when the window is wide enough, fewer columns stacking whole subjects when not.
// One control paints them all, double-buffered, so a once-a-second refresh never flickers.
//
// A panel has, top to bottom: a title bar (title, subtitle, the main figure on the right), a
// two-minute graph, facts (label ... value, in columns), meters (a name, a figure and a thin bar)
// and lines (text, a 60-second activity strip, or a row of small bars such as per-core load).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BarkBarkTracker
{
    // The last values of a figure, oldest first, for the graphs.
    public sealed class History
    {
        public const int Length = 120;
        readonly float[] values = new float[Length];
        int count, next;

        public void Add(float? v)
        {
            values[next] = v.HasValue ? v.Value : float.NaN;
            next = (next + 1) % Length;
            if (count < Length) count++;
        }

        public int Count { get { return count; } }
        public float this[int i] { get { return values[(next - count + i + Length * 2) % Length]; } }

        public float Max()
        {
            float m = 0;
            for (int i = 0; i < count; i++) if (!float.IsNaN(this[i]) && this[i] > m) m = this[i];
            return m;
        }
    }

    public sealed class Fact
    {
        public string Label, Value;
        public Color Color;
        public Fact(string label, string value, Color color) { Label = label; Value = value; Color = color; }
    }

    public sealed class Meter
    {
        public string Label, Text;
        public float? Fraction;   // 0-1; null: no bar
        public Color Color;
        public bool Dim;          // a disconnected device's last known value
        public string Tag;        // an app's name: the row can be clicked
        public Meter(string label, float? fraction, string text, Color color) { Label = label; Fraction = fraction; Text = text; Color = color; }
    }

    public sealed class Span
    {
        public string Text;
        public Color Color;
        public bool Bold;
        public Span(string text, Color color, bool bold = false) { Text = text; Color = color; Bold = bold; }
    }

    // One line of a panel: text, an activity strip, or small bars.
    public sealed class Line
    {
        public List<Span> Spans;
        public long[] Up, Down;   // strip: Up drawn above the middle (reads, downloads), Down below
        public float[] Bars;      // 0-100 each
        public string Tag;

        public static Line Text(params Span[] spans) { return new Line { Spans = new List<Span>(spans) }; }
        public static Line Strip(long[] up, long[] down) { return new Line { Up = up, Down = down }; }
        public static Line Of(float[] bars) { return new Line { Bars = bars }; }

        public string Plain { get { if (Spans == null) return ""; string s = ""; foreach (Span p in Spans) s += p.Text; return s; } }
    }

    public sealed class Card
    {
        public string Key = "", Title = "", Subtitle = "";
        public Color Accent = Theme.Accent;
        public string Big = "", BigNote = "";
        public Color BigColor = Theme.Text;
        public History Graph, Graph2;          // Graph2 drawn as a thin second line (e.g. upload)
        public float GraphScale = 100;         // 0: scale to the highest value shown
        public Color Graph2Color = Theme.Accent2;
        public List<Fact> Facts = new List<Fact>();
        public List<Meter> Meters = new List<Meter>();
        public List<Line> Lines = new List<Line>();
        public string Empty = "";              // shown when there is nothing else
        public int Group;                      // its column: cards of a group stay together, in order
    }

    public sealed class Dashboard : Control
    {
        List<Card> cards = new List<Card>();
        readonly Font titleFont, subFont, bigFont, textFont, boldFont;

        public Dashboard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Back;
            titleFont = Theme.Mono(9f, FontStyle.Bold);
            subFont = Theme.Mono(8f);
            bigFont = Theme.Mono(10.5f, FontStyle.Bold);
            textFont = Theme.Mono(8.5f);
            boldFont = Theme.Mono(8.5f, FontStyle.Bold);
        }

        public IList<Card> Cards { get { return cards; } }

        public void SetCards(List<Card> list)
        {
            cards = list;
            Relayout();
            Invalidate();
        }

        readonly List<Rectangle> boxes = new List<Rectangle>();

        int Pad { get { return Theme.Px(8); } }
        public static int MinColumn { get { return Theme.Px(300); } }

        // Where a card is drawn (empty when it isn't shown).
        public Rectangle BoxOf(Card c)
        {
            int i = cards.IndexOf(c);
            return i >= 0 && i < boxes.Count ? boxes[i] : Rectangle.Empty;
        }

        // Where a meter is drawn.
        public Rectangle BoxOf(Card c, Meter m)
        {
            Rectangle r = BoxOf(c);
            int k = c.Meters.IndexOf(m);
            if (r.IsEmpty || k < 0) return Rectangle.Empty;
            return new Rectangle(r.X + Inset, MetersTop(c, r) + k * MeterH, r.Width - 2 * Inset, MeterH);
        }

        // The meter under a point, if any.
        public Meter MeterAt(Point p)
        {
            for (int i = 0; i < cards.Count && i < boxes.Count; i++)
            {
                if (!boxes[i].Contains(p)) continue;
                Card c = cards[i];
                int y = MetersTop(c, boxes[i]);
                for (int k = 0; k < c.Meters.Count; k++, y += MeterH)
                    if (p.Y >= y && p.Y < y + MeterH) return c.Meters[k];
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Meter m = MeterAt(e.Location);
            Cursor want = m != null && m.Tag != null ? Cursors.Hand : Cursors.Default;
            if (Cursor != want) Cursor = want;
        }

        // The groups in order, each a column when they all fit; otherwise whole groups go to the
        // shortest column.
        public void Relayout()
        {
            boxes.Clear();
            int pad = Pad, width = Math.Max(MinColumn + 2 * pad, ClientSize.Width);
            List<int> order = new List<int>();
            Dictionary<int, List<int>> groups = new Dictionary<int, List<int>>();
            for (int k = 0; k < cards.Count; k++)
            {
                List<int> g;
                if (!groups.TryGetValue(cards[k].Group, out g)) { groups[cards[k].Group] = g = new List<int>(); order.Add(cards[k].Group); }
                g.Add(k);
            }
            int cols = Math.Max(1, Math.Min(Math.Max(1, order.Count), (width - pad) / (MinColumn + pad)));
            int cw = (width - pad * (cols + 1)) / cols;
            int[] colY = new int[cols];
            for (int i = 0; i < cols; i++) colY[i] = pad;
            Rectangle[] at = new Rectangle[cards.Count];
            for (int gi = 0; gi < order.Count; gi++)
            {
                int best = 0;
                if (cols >= order.Count) best = gi;
                else for (int i = 1; i < cols; i++) if (colY[i] < colY[best]) best = i;
                foreach (int k in groups[order[gi]])
                {
                    int h = HeightOf(cards[k], cw);
                    at[k] = new Rectangle(pad + best * (cw + pad), colY[best], cw, h);
                    colY[best] += h + pad;
                }
            }
            boxes.AddRange(at);
            int total = pad;
            foreach (int y in colY) total = Math.Max(total, y);
            if (Height != total) Height = total;
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            Relayout();
        }

        int Inset { get { return Theme.Px(8); } }
        int HeaderH { get { return Theme.Px(24); } }
        int GraphH { get { return Theme.Px(38); } }
        int FactH { get { return Theme.Px(15); } }
        int MeterH { get { return Theme.Px(22); } }
        int TextH { get { return Theme.Px(15); } }
        int StripH { get { return Theme.Px(26); } }
        int BarsH { get { return Theme.Px(18); } }

        int LineH(Line l) { return l.Spans != null ? TextH : l.Bars != null ? BarsH : StripH; }

        int HeightOf(Card c, int width)
        {
            int h = HeaderH + Theme.Px(4);
            if (c.Graph != null) h += GraphH + Theme.Px(4);
            if (c.Facts.Count > 0) h += Rows(c.Facts.Count, width) * FactH + Theme.Px(3);
            h += c.Meters.Count * MeterH;
            foreach (Line l in c.Lines) h += LineH(l);
            if (c.Graph == null && c.Facts.Count == 0 && c.Meters.Count == 0 && c.Lines.Count == 0) h += TextH * 2;
            return h + Theme.Px(5);
        }

        int FactCols(int width) { return width >= Theme.Px(420) ? 3 : 2; }
        int Rows(int n, int width) { return (n + FactCols(width) - 1) / FactCols(width); }

        int MetersTop(Card c, Rectangle r)
        {
            int y = r.Y + HeaderH + Theme.Px(4);
            if (c.Graph != null) y += GraphH + Theme.Px(4);
            if (c.Facts.Count > 0) y += Rows(c.Facts.Count, r.Width) * FactH + Theme.Px(3);
            return y;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            for (int i = 0; i < cards.Count && i < boxes.Count; i++)
                if (boxes[i].IntersectsWith(e.ClipRectangle)) Draw(g, cards[i], boxes[i]);
        }

        const TextFormatFlags Plain = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

        void Draw(Graphics g, Card c, Rectangle r)
        {
            using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillRectangle(b, r);
            using (Pen p = new Pen(Theme.Line)) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            using (SolidBrush b = new SolidBrush(Theme.Bar)) g.FillRectangle(b, r.X + 1, r.Y + 1, r.Width - 2, HeaderH - 1);
            using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, r.X, r.Y + HeaderH, r.Right - 1, r.Y + HeaderH);

            int x = r.X + Inset, w = r.Width - 2 * Inset;
            // title bar: TITLE  subtitle ............ big note
            int ty = r.Y + (HeaderH - TextRenderer.MeasureText(g, "X", titleFont, Size.Empty, Plain).Height) / 2;
            Size bigSize = c.Big.Length > 0 ? TextRenderer.MeasureText(g, c.Big, bigFont, Size.Empty, Plain) : Size.Empty;
            Size noteSize = c.Big.Length > 0 && c.BigNote.Length > 0 ? TextRenderer.MeasureText(g, " " + c.BigNote, subFont, Size.Empty, Plain) : Size.Empty;
            int right = r.Right - Inset;
            if (noteSize.Width > 0) { TextRenderer.DrawText(g, " " + c.BigNote, subFont, new Point(right - noteSize.Width, ty + 1), Theme.SubText, Plain); right -= noteSize.Width; }
            if (bigSize.Width > 0) { TextRenderer.DrawText(g, c.Big, bigFont, new Point(right - bigSize.Width, ty - Theme.Px(1)), c.BigColor, Plain); right -= bigSize.Width + Theme.Px(8); }
            string title = c.Title.ToUpperInvariant();
            Size ts = TextRenderer.MeasureText(g, title, titleFont, Size.Empty, Plain);
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(x, ty, right - x, ts.Height), Theme.Text, Plain | TextFormatFlags.EndEllipsis);
            if (c.Subtitle.Length > 0 && x + ts.Width + Theme.Px(8) < right)
                TextRenderer.DrawText(g, c.Subtitle, subFont, new Rectangle(x + ts.Width + Theme.Px(8), ty + 1, right - x - ts.Width - Theme.Px(8), ts.Height), Theme.SubText,
                                      Plain | TextFormatFlags.EndEllipsis);
            int y = r.Y + HeaderH + Theme.Px(4);

            if (c.Graph != null)
            {
                DrawGraph(g, c, new Rectangle(x, y, w, GraphH));
                y += GraphH + Theme.Px(4);
            }

            if (c.Facts.Count > 0)
            {
                int cols = FactCols(r.Width), gap = Theme.Px(14), fw = (w - gap * (cols - 1)) / cols;
                for (int i = 0; i < c.Facts.Count; i++)
                {
                    Fact f = c.Facts[i];
                    // column-major: read down, then across
                    int rows = Rows(c.Facts.Count, r.Width), col = i / rows, row = i % rows;
                    Rectangle cell = new Rectangle(x + col * (fw + gap), y + row * FactH, fw, FactH);
                    Size vs = TextRenderer.MeasureText(g, f.Value, boldFont, Size.Empty, Plain);
                    TextRenderer.DrawText(g, f.Value, boldFont, new Point(cell.Right - vs.Width, cell.Y), f.Color, Plain);
                    TextRenderer.DrawText(g, f.Label, textFont, new Rectangle(cell.X, cell.Y, Math.Max(0, cell.Width - vs.Width - Theme.Px(6)), FactH), Theme.SubText, Plain | TextFormatFlags.EndEllipsis);
                }
                y += Rows(c.Facts.Count, r.Width) * FactH + Theme.Px(3);
            }

            foreach (Meter m in c.Meters)
            {
                DrawMeter(g, m, new Rectangle(x, y, w, MeterH));
                y += MeterH;
            }

            foreach (Line l in c.Lines)
            {
                int h = LineH(l);
                Rectangle lr = new Rectangle(x, y, w, h);
                if (l.Spans != null) DrawSpans(g, l.Spans, lr);
                else if (l.Bars != null) DrawBars(g, l.Bars, lr);
                else DrawStrip(g, l, lr);
                y += h;
            }

            if (c.Graph == null && c.Facts.Count == 0 && c.Meters.Count == 0 && c.Lines.Count == 0 && c.Empty.Length > 0)
                TextRenderer.DrawText(g, c.Empty, textFont, new Rectangle(x, y, w, TextH * 2), Theme.SubText, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        void DrawSpans(Graphics g, List<Span> spans, Rectangle r)
        {
            int x = r.X;
            foreach (Span s in spans)
            {
                if (x >= r.Right) break;
                Font f = s.Bold ? boldFont : textFont;
                Size sz = TextRenderer.MeasureText(g, s.Text, f, Size.Empty, Plain);
                TextRenderer.DrawText(g, s.Text, f, new Rectangle(x, r.Y, r.Right - x, r.Height), s.Color, Plain | TextFormatFlags.EndEllipsis);
                x += sz.Width;
            }
        }

        void DrawMeter(Graphics g, Meter m, Rectangle r)
        {
            Color text = m.Dim ? Theme.Dim : Theme.Text;
            Size ts = TextRenderer.MeasureText(g, m.Text, boldFont, Size.Empty, Plain);
            TextRenderer.DrawText(g, m.Label, textFont, new Rectangle(r.X, r.Y + Theme.Px(1), Math.Max(0, r.Width - ts.Width - Theme.Px(8)), TextH), text, Plain | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, m.Text, boldFont, new Point(r.Right - ts.Width, r.Y + Theme.Px(1)), m.Dim ? Theme.Dim : (m.Color == Theme.Warn || m.Color == Theme.Bad ? m.Color : Theme.Text), Plain);
            if (!m.Fraction.HasValue) return;
            Rectangle track = new Rectangle(r.X, r.Y + Theme.Px(18), r.Width, Math.Max(2, Theme.Px(2)));
            using (SolidBrush b = new SolidBrush(Theme.Track)) g.FillRectangle(b, track);
            float f = Math.Max(0, Math.Min(1, m.Fraction.Value));
            if (f > 0)
                using (SolidBrush b = new SolidBrush(m.Dim ? Theme.Dim : m.Color))
                    g.FillRectangle(b, track.X, track.Y, Math.Max(1, (int)(track.Width * f)), track.Height);
        }

        // Small bars side by side (per-core load), 0-100.
        void DrawBars(Graphics g, float[] bars, Rectangle r)
        {
            if (bars.Length == 0) return;
            int h = r.Height - Theme.Px(4), gap = Math.Max(1, Theme.Px(1));
            float bw = (r.Width - gap * (bars.Length - 1)) / (float)bars.Length;
            using (SolidBrush track = new SolidBrush(Theme.Track))
            using (SolidBrush fill = new SolidBrush(Theme.Accent))
            using (SolidBrush hot = new SolidBrush(Theme.Warn))
                for (int i = 0; i < bars.Length; i++)
                {
                    float bx = r.X + i * (bw + gap);
                    g.FillRectangle(track, bx, r.Y + Theme.Px(2), Math.Max(1, bw), h);
                    float v = Math.Max(0, Math.Min(100, bars[i])) / 100f;
                    float bh = Math.Max(v > 0 ? 1 : 0, h * v);
                    g.FillRectangle(v >= 0.9f ? hot : fill, bx, r.Y + Theme.Px(2) + h - bh, Math.Max(1, bw), bh);
                }
        }

        // The last 60 s at 100 ms: one column per pixel (the busiest tick it covers), reads/downloads
        // up from the middle, writes/uploads down. Log scale, so small bursts still show beside big ones.
        void DrawStrip(Graphics g, Line l, Rectangle r)
        {
            Rectangle area = new Rectangle(r.X, r.Y + Theme.Px(1), r.Width, r.Height - Theme.Px(3));
            using (SolidBrush b = new SolidBrush(Theme.Back)) g.FillRectangle(b, area);
            int mid = l.Down != null ? area.Y + area.Height / 2 : area.Bottom;
            using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, area.X, mid, area.Right - 1, mid);
            long peak = 1;
            foreach (long[] a in new[] { l.Up, l.Down }) if (a != null) foreach (long v in a) if (v > peak) peak = v;
            double logPeak = Math.Log(1 + peak / 1024.0);
            int half = l.Down != null ? area.Height / 2 - 1 : area.Height - 1;
            using (Pen up = new Pen(Theme.Accent))
            using (Pen down = new Pen(Theme.Accent2))
                for (int px = 0; px < area.Width; px++)
                {
                    if (l.Up != null) Column(g, up, l.Up, px, area.Width, area.X + px, mid, -half, logPeak);
                    if (l.Down != null) Column(g, down, l.Down, px, area.Width, area.X + px, mid + 1, half, logPeak);
                }
        }

        static void Column(Graphics g, Pen pen, long[] a, int px, int width, int x, int y0, int span, double logPeak)
        {
            int from = px * a.Length / width, to = Math.Max(from + 1, (px + 1) * a.Length / width);
            long v = 0;
            for (int i = from; i < to && i < a.Length; i++) if (a[i] > v) v = a[i];
            if (v <= 0 || logPeak <= 0) return;
            int h = (int)Math.Ceiling(Math.Log(1 + v / 1024.0) / logPeak * Math.Abs(span));
            if (h < 1) h = 1;
            g.DrawLine(pen, x, y0, x, y0 + Math.Sign(span) * h);
        }

        void DrawGraph(Graphics g, Card c, Rectangle r)
        {
            using (SolidBrush b = new SolidBrush(Theme.Back)) g.FillRectangle(b, r);
            using (Pen grid = new Pen(Theme.Line))
            {
                grid.DashStyle = DashStyle.Dot;
                for (int i = 1; i < 4; i++) g.DrawLine(grid, r.X, r.Y + r.Height * i / 4, r.Right, r.Y + r.Height * i / 4);
            }
            float scale = c.GraphScale;
            if (scale <= 0)
            {
                scale = Math.Max(c.Graph.Max(), c.Graph2 != null ? c.Graph2.Max() : 0);
                if (scale <= 0) scale = 1;
                scale *= 1.1f;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (c.Graph2 != null) LineOf(g, c.Graph2, r, scale, c.Graph2Color, false);
            LineOf(g, c.Graph, r, scale, c.Accent, true);
            g.SmoothingMode = SmoothingMode.None;
        }

        static void LineOf(Graphics g, History h, Rectangle r, float scale, Color color, bool fill)
        {
            if (h.Count < 2) return;
            float step = (float)r.Width / (History.Length - 1);
            List<PointF> pts = new List<PointF>();
            float x0 = r.Right - (h.Count - 1) * step;
            for (int i = 0; i < h.Count; i++)
            {
                float v = h[i];
                if (float.IsNaN(v)) continue;
                float y = r.Bottom - 1 - Math.Max(0, Math.Min(1, v / scale)) * (r.Height - 2);
                pts.Add(new PointF(x0 + i * step, y));
            }
            if (pts.Count < 2) return;
            if (fill)
            {
                List<PointF> area = new List<PointF>(pts);
                area.Add(new PointF(pts[pts.Count - 1].X, r.Bottom));
                area.Add(new PointF(pts[0].X, r.Bottom));
                using (SolidBrush b = new SolidBrush(Color.FromArgb(40, color))) g.FillPolygon(b, area.ToArray());
            }
            using (Pen p = new Pen(color, Theme.Scale * 1.2f)) g.DrawLines(p, pts.ToArray());
        }
    }
}
