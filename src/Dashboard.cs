// The overview page: cards (CPU, each GPU, memory, network, disks, batteries) laid out in as many
// columns as fit, each with a big figure, a two-minute graph, facts and bars. One control paints
// them all, double-buffered, so a once-a-second refresh never flickers.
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

    public sealed class Card
    {
        public string Key = "", Title = "", Subtitle = "";
        public Color Accent = Theme.Cpu;
        public string Big = "", BigNote = "";
        public Color BigColor = Theme.Text;
        public History Graph, Graph2;          // Graph2 drawn as a thin second line (e.g. upload)
        public float GraphScale = 100;         // 0: scale to the highest value shown
        public Color Graph2Color = Theme.Net;
        public List<Fact> Facts = new List<Fact>();
        public List<Meter> Meters = new List<Meter>();
        public string Empty = "";              // shown when there is nothing else
        public Card Under;                     // placed right below this card, in its column
    }

    public sealed class Dashboard : Control
    {
        List<Card> cards = new List<Card>();
        readonly Font titleFont, subFont, bigFont, noteFont, factLabelFont, factFont;

        public Dashboard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Back;
            titleFont = Theme.Ui(10.5f, FontStyle.Bold);
            subFont = Theme.Ui(8.5f);
            bigFont = Theme.Ui(24f, FontStyle.Bold);
            noteFont = Theme.Ui(9f);
            factLabelFont = Theme.Ui(8.5f);
            factFont = Theme.Ui(9.5f, FontStyle.Bold);
        }

        public IList<Card> Cards { get { return cards; } }

        public void SetCards(List<Card> list)
        {
            cards = list;
            Relayout();
            Invalidate();
        }

        // Where each card goes; the control's height follows its content (its parent scrolls).
        readonly List<Rectangle> boxes = new List<Rectangle>();

        int Pad { get { return Theme.Px(14); } }

        // Where a card is drawn (empty when it isn't shown).
        public Rectangle BoxOf(Card c)
        {
            int i = cards.IndexOf(c);
            return i >= 0 && i < boxes.Count ? boxes[i] : Rectangle.Empty;
        }

        // The bar row under a point, if any.
        public Meter MeterAt(Point p)
        {
            for (int i = 0; i < cards.Count && i < boxes.Count; i++)
            {
                if (!boxes[i].Contains(p)) continue;
                Card c = cards[i];
                Rectangle r = boxes[i];
                int y = MetersTop(c, r);
                for (int k = 0; k < c.Meters.Count; k++, y += MeterH)
                    if (p.Y >= y && p.Y < y + MeterH) return c.Meters[k];
            }
            return null;
        }

        // Where a meter is drawn, for tests and menus.
        public Rectangle BoxOf(Card c, Meter m)
        {
            Rectangle r = BoxOf(c);
            int k = c.Meters.IndexOf(m);
            if (r.IsEmpty || k < 0) return Rectangle.Empty;
            int inset = Theme.Px(16);
            return new Rectangle(r.X + inset, MetersTop(c, r) + k * MeterH, r.Width - 2 * inset, MeterH);
        }

        int MetersTop(Card c, Rectangle r)
        {
            int y = r.Y + HeaderH;
            if (c.Big.Length > 0) y += BigH;
            if (c.Graph != null) y += GraphH + Theme.Px(8);
            if (c.Facts.Count > 0) y += ((c.Facts.Count + FactCols(r.Width) - 1) / FactCols(r.Width)) * FactH + Theme.Px(4);
            return y;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Meter m = MeterAt(e.Location);
            Cursor want = m != null && m.Tag != null ? Cursors.Hand : Cursors.Default;
            if (Cursor != want) Cursor = want;
        }

        public void Relayout()
        {
            boxes.Clear();
            int pad = Pad, width = Math.Max(Theme.Px(300), ClientSize.Width);
            int cols = Math.Max(1, (width - pad) / (Theme.Px(280) + pad));
            cols = Math.Min(cols, Math.Max(1, cards.Count));
            int cw = (width - pad * (cols + 1)) / cols;
            int[] colY = new int[cols];
            for (int i = 0; i < cols; i++) colY[i] = pad;
            Rectangle[] at = new Rectangle[cards.Count];
            for (int k = 0; k < cards.Count; k++)
            {
                Card c = cards[k];
                if (c.Under != null && cards.Contains(c.Under)) continue;   // goes with the card it belongs under
                // the card and the cards that belong under it, as one block in the shortest column
                List<int> block = new List<int> { k };
                for (int j = 0; j < cards.Count; j++) if (cards[j].Under == c) block.Add(j);
                int best = 0;
                for (int i = 1; i < cols; i++) if (colY[i] < colY[best]) best = i;
                foreach (int j in block)
                {
                    int h = HeightOf(cards[j], cw);
                    at[j] = new Rectangle(pad + best * (cw + pad), colY[best], cw, h);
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

        int HeaderH { get { return Theme.Px(46); } }
        int BigH { get { return Theme.Px(50); } }
        int GraphH { get { return Theme.Px(60); } }
        int FactH { get { return Theme.Px(38); } }
        int MeterH { get { return Theme.Px(36); } }

        int HeightOf(Card c, int width)
        {
            int h = HeaderH;
            if (c.Big.Length > 0) h += BigH;
            if (c.Graph != null) h += GraphH + Theme.Px(8);
            if (c.Facts.Count > 0) h += ((c.Facts.Count + FactCols(width) - 1) / FactCols(width)) * FactH + Theme.Px(4);
            h += c.Meters.Count * MeterH;
            if (c.Big.Length == 0 && c.Graph == null && c.Facts.Count == 0 && c.Meters.Count == 0) h += Theme.Px(30);
            return h + Theme.Px(12);
        }

        static int FactCols(int width) { return width >= Theme.Px(300) ? 3 : 2; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            for (int i = 0; i < cards.Count && i < boxes.Count; i++)
                if (boxes[i].IntersectsWith(e.ClipRectangle)) Draw(g, cards[i], boxes[i]);
        }

        void Draw(Graphics g, Card c, Rectangle r)
        {
            int inset = Theme.Px(16);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Rounded(r, Theme.Px(10)))
            using (SolidBrush b = new SolidBrush(Theme.Card))
            using (Pen p = new Pen(Theme.Line))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            // accent stripe left of the title
            using (SolidBrush b = new SolidBrush(c.Accent))
                g.FillRectangle(b, r.X + inset, r.Y + Theme.Px(15), Theme.Px(4), Theme.Px(18));
            g.SmoothingMode = SmoothingMode.None;

            int x = r.X + inset, w = r.Width - 2 * inset, y = r.Y + Theme.Px(10);
            Rectangle titleBox = new Rectangle(x + Theme.Px(12), y, w - Theme.Px(12), Theme.Px(22));
            TextRenderer.DrawText(g, c.Title, titleFont, titleBox, Theme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
            if (c.Subtitle.Length > 0)
                TextRenderer.DrawText(g, c.Subtitle, subFont, new Rectangle(titleBox.X, y + Theme.Px(20), titleBox.Width, Theme.Px(16)), Theme.SubText,
                                      TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            y = r.Y + HeaderH;

            if (c.Big.Length > 0)
            {
                Size bs = TextRenderer.MeasureText(g, c.Big, bigFont, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, c.Big, bigFont, new Point(x - Theme.Px(2), y), c.BigColor, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                if (c.BigNote.Length > 0)
                    TextRenderer.DrawText(g, c.BigNote, noteFont, new Rectangle(x + bs.Width + Theme.Px(8), y, w - bs.Width - Theme.Px(8), bs.Height - Theme.Px(4)),
                                          Theme.SubText, TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                y += BigH;
            }

            if (c.Graph != null)
            {
                DrawGraph(g, c, new Rectangle(x, y, w, GraphH));
                y += GraphH + Theme.Px(8);
            }

            if (c.Facts.Count > 0)
            {
                int cols = FactCols(r.Width), fw = w / cols;
                for (int i = 0; i < c.Facts.Count; i++)
                {
                    Fact f = c.Facts[i];
                    int fx = x + (i % cols) * fw, fy = y + (i / cols) * FactH;
                    TextRenderer.DrawText(g, f.Label, factLabelFont, new Rectangle(fx, fy, fw - Theme.Px(6), Theme.Px(16)), Theme.SubText, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    TextRenderer.DrawText(g, f.Value, factFont, new Rectangle(fx, fy + Theme.Px(15), fw - Theme.Px(6), Theme.Px(20)), f.Color, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
                y += ((c.Facts.Count + cols - 1) / cols) * FactH + Theme.Px(4);
            }

            foreach (Meter m in c.Meters)
            {
                DrawMeter(g, m, new Rectangle(x, y, w, MeterH));
                y += MeterH;
            }

            if (c.Big.Length == 0 && c.Graph == null && c.Facts.Count == 0 && c.Meters.Count == 0 && c.Empty.Length > 0)
                TextRenderer.DrawText(g, c.Empty, noteFont, new Rectangle(x, y, w, Theme.Px(30)), Theme.SubText, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        void DrawMeter(Graphics g, Meter m, Rectangle r)
        {
            Color text = m.Dim ? Theme.Dim : Theme.Text;
            Size ts = TextRenderer.MeasureText(g, m.Text, factFont, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, m.Label, noteFont, new Rectangle(r.X, r.Y, r.Width - ts.Width - Theme.Px(8), Theme.Px(18)), text,
                                  TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, m.Text, factFont, new Rectangle(r.Right - ts.Width - Theme.Px(2), r.Y, ts.Width + Theme.Px(2), Theme.Px(18)),
                                  m.Dim ? Theme.Dim : m.Color, TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (!m.Fraction.HasValue) return;
            Rectangle track = new Rectangle(r.X, r.Y + Theme.Px(21), r.Width, Theme.Px(6));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Rounded(track, track.Height / 2))
            using (SolidBrush b = new SolidBrush(Theme.Track))
                g.FillPath(b, p);
            float f = Math.Max(0, Math.Min(1, m.Fraction.Value));
            if (f > 0)
            {
                Rectangle fill = new Rectangle(track.X, track.Y, Math.Max(track.Height, (int)(track.Width * f)), track.Height);
                using (GraphicsPath p = Rounded(fill, track.Height / 2))
                using (SolidBrush b = new SolidBrush(m.Dim ? Theme.Mix(m.Color, Theme.Card, 0.6f) : m.Color))
                    g.FillPath(b, p);
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        void DrawGraph(Graphics g, Card c, Rectangle r)
        {
            using (SolidBrush b = new SolidBrush(Theme.Mix(Theme.Card, Theme.Back, 0.5f)))
                g.FillRectangle(b, r);
            using (Pen grid = new Pen(Theme.Mix(Theme.Line, Theme.Card, 0.4f)))
            {
                grid.DashStyle = DashStyle.Dot;
                g.DrawLine(grid, r.X, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2);
            }
            float scale = c.GraphScale;
            if (scale <= 0)
            {
                scale = Math.Max(c.Graph.Max(), c.Graph2 != null ? c.Graph2.Max() : 0);
                if (scale <= 0) scale = 1;
                scale *= 1.15f;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (c.Graph2 != null) Line(g, c.Graph2, r, scale, c.Graph2Color, false);
            Line(g, c.Graph, r, scale, c.Accent, true);
            g.SmoothingMode = SmoothingMode.None;
        }

        static void Line(Graphics g, History h, Rectangle r, float scale, Color color, bool fill)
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
                using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(90, color), Color.FromArgb(8, color), LinearGradientMode.Vertical))
                    g.FillPolygon(b, area.ToArray());
            }
            using (Pen p = new Pen(color, fill ? Theme.Scale * 1.6f : Theme.Scale * 1.2f))
                g.DrawLines(p, pts.ToArray());
        }

        static GraphicsPath Rounded(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
