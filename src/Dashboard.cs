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
using System.Drawing.Imaging;
using System.Globalization;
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
        public string UpLabel = "R", DownLabel = "W";   // strip: what the two halves are, for the hover readout
        public float TickS = 0.1f;                      // strip: seconds per value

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
        public Color Graph2Color = Theme.Write;
        public Color? GraphColor;              // the main line; default: Accent
        public string GraphLabel = "", Graph2Label = "";
        public string GraphFormat = "";        // "%" or "rate"; "": rate when GraphScale is 0, else %   // hover readout: what the lines are (default: the title)
        public float GraphTickS = 1;           // seconds per point
        public List<Fact> Facts = new List<Fact>();
        public List<Meter> Meters = new List<Meter>();
        public List<Line> Lines = new List<Line>();
        public string Empty = "";              // shown when there is nothing else
        public int Group;                      // its column: cards of a group stay together, in order
    }

    public sealed class Dashboard : Control
    {
        List<Card> cards = new List<Card>();
        // One size for everything (titles, figures, labels); bold for titles and values.
        Font titleFont, subFont, bigFont, textFont, boldFont;
        public const float FontPoints = 9f;

        public Dashboard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Back;
            MakeFonts();
        }

        // ---- zoom: every size and font of the overview times this ----

        float zoom = 1f;
        public const float MinZoom = 0.7f, MaxZoom = 3f;
        public event Action ZoomChanged;

        public float Zoom
        {
            get { return zoom; }
            set
            {
                float z = Math.Max(MinZoom, Math.Min(MaxZoom, value));
                if (Math.Abs(z - zoom) < 0.001f) return;
                zoom = z;
                MakeFonts();
                if (ZoomChanged != null) ZoomChanged();
                Relayout();
                Invalidate();
            }
        }

        int Z(float v) { return (int)Math.Round(v * Theme.Scale * zoom); }

        void MakeFonts()
        {
            Font[] old = { titleFont, subFont, bigFont, textFont, boldFont };
            float pt = FontPoints * zoom;
            textFont = Theme.Mono(pt);
            boldFont = Theme.Mono(pt, FontStyle.Bold);
            titleFont = boldFont;
            subFont = textFont;
            bigFont = boldFont;
            foreach (Font f in old) if (f != null && f != textFont && f != boldFont) f.Dispose();
        }

        // The largest zoom at which every subject still gets its own column and everything fits in
        // width × height (a screen without scrolling). If no zoom keeps the columns side by side, the
        // largest that fits the height.
        // chromePerZoom: what else in the window grows with the zoom (header, tabs), in pixels at zoom 1.
        public float FitZoom(int width, int height, float chromePerZoom = 0)
        {
            float keep = zoom;
            try
            {
                for (float z = MaxZoom; z >= MinZoom - 0.001f; z -= 0.05f)
                {
                    zoom = z;
                    if (ColumnsThatFit(width, height - (int)Math.Ceiling(chromePerZoom * z)) > 0) return z;
                }
            }
            finally { zoom = keep; }
            return MinZoom;
        }

        // The height the overview has without scrolling (set by the window); 0: unknown.
        public int FitHeight;

        // At the current zoom: the fewest columns (one per group or more) whose layout fits in
        // width x height, or 0 when none does. More columns than groups: the cards flow down one
        // column and on into the next, in order, like a newspaper.
        int ColumnsThatFit(int width, int height)
        {
            int groups = Groups().Count, max = MaxColumns(width), cols;
            for (int c = Math.Min(groups, max); c <= max; c++)
                if (Measure(width, null, out cols, c, height) <= height) return c;
            return 0;
        }

        int MaxColumns(int width) { return Math.Max(1, (Math.Max(MinColumn + 2 * Pad, width) - Pad) / (MinColumn + Pad)); }

        public IList<Card> Cards { get { return cards; } }

        public void SetCards(List<Card> list)
        {
            CancelMove();
            cards = list;
            layoutGroups = null;
            Relayout();
            Invalidate();
        }

        readonly List<Rectangle> boxes = new List<Rectangle>();

        int Pad { get { return Z(8); } }
        public int MinColumn { get { return Z(330); } }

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

        // Keep the sensor list in its original order. Only the local Overview swaps slots.
        internal string OverviewOrder;
        internal event Action<string> OrderChanged;
        sealed class DropTarget
        {
            public string Unit;
            public bool After;
            public int LineX, LineY, LineW;
        }

        string moving;
        DropTarget drop;
        Rectangle dragThreshold;
        Point dragStart, dragPos;
        Bitmap dragGhost;
        Point dragGhostOffset;
        Rectangle dragGhostRect;
        bool dragging;
        System.Windows.Forms.Timer scrollTimer;

        static bool SameDrop(DropTarget a, DropTarget b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            return a.Unit == b.Unit && a.After == b.After && a.LineX == b.LineX && a.LineY == b.LineY && a.LineW == b.LineW;
        }

        // Visual columns of unit keys on screen, sorted left-to-right then top-to-bottom.
        List<List<string>> VisualColumns()
        {
            Dictionary<int, List<KeyValuePair<int, string>>> byX = new Dictionary<int, List<KeyValuePair<int, string>>>();
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < cards.Count && i < boxes.Count; i++)
            {
                if (boxes[i].IsEmpty) continue;
                string key = Unit(cards[i]);
                if (!seen.Add(key)) continue;
                Rectangle b = UnitBounds(key);
                List<KeyValuePair<int, string>> list;
                if (!byX.TryGetValue(b.X, out list)) byX[b.X] = list = new List<KeyValuePair<int, string>>();
                list.Add(new KeyValuePair<int, string>(b.Y, key));
            }
            List<int> xs = new List<int>(byX.Keys);
            xs.Sort();
            List<List<string>> cols = new List<List<string>>();
            foreach (int x in xs)
            {
                List<KeyValuePair<int, string>> list = byX[x];
                list.Sort(delegate(KeyValuePair<int, string> a, KeyValuePair<int, string> b) { return a.Key.CompareTo(b.Key); });
                List<string> col = new List<string>();
                foreach (KeyValuePair<int, string> kv in list) col.Add(kv.Value);
                if (col.Count > 0) cols.Add(col);
            }
            return cols;
        }

        bool IsNoOpDrop(List<List<string>> cols, string from, string anchor, bool after)
        {
            if (anchor == from) return true;
            for (int c = 0; c < cols.Count; c++)
            {
                int fi = cols[c].IndexOf(from);
                int ai = cols[c].IndexOf(anchor);
                if (fi >= 0 && ai >= 0)
                    return (!after && ai == fi + 1) || (after && ai == fi - 1);
            }
            return false;
        }

        DropTarget HitDrop(Point p)
        {
            if (OverviewOrder == null || moving == null) return null;
            List<List<string>> cols = VisualColumns();
            int halfPad = Pad / 2;
            for (int c = 0; c < cols.Count; c++)
            {
                List<string> col = cols[c];
                if (col.Count == 0) continue;
                Rectangle first = UnitBounds(col[0]);
                Rectangle last = UnitBounds(col[col.Count - 1]);
                if (p.X < first.X - halfPad || p.X >= first.Right + halfPad) continue;

                // Directly over a unit in this column: upper half inserts before, lower half after.
                for (int i = 0; i < col.Count; i++)
                {
                    string u = col[i];
                    Rectangle b = UnitBounds(u);
                    if (p.Y < b.Top - halfPad || p.Y >= b.Bottom + halfPad) continue;
                    bool after = p.Y >= b.Top + b.Height / 2;
                    if (IsNoOpDrop(cols, moving, u, after)) return null;
                    return new DropTarget
                    {
                        Unit = u,
                        After = after,
                        LineX = b.X,
                        LineW = b.Width,
                        LineY = after ? b.Bottom + halfPad : b.Top - halfPad
                    };
                }

                // Above the top card of this column.
                if (p.Y < first.Top - halfPad)
                {
                    string u = col[0];
                    if (IsNoOpDrop(cols, moving, u, false)) return null;
                    return new DropTarget
                    {
                        Unit = u,
                        After = false,
                        LineX = first.X,
                        LineW = first.Width,
                        LineY = first.Top - halfPad
                    };
                }

                // Below the last card of this column.
                if (p.Y >= last.Bottom + halfPad)
                {
                    string u = col[col.Count - 1];
                    if (IsNoOpDrop(cols, moving, u, true)) return null;
                    return new DropTarget
                    {
                        Unit = u,
                        After = true,
                        LineX = last.X,
                        LineW = last.Width,
                        LineY = last.Bottom + halfPad
                    };
                }
            }
            return null;
        }

        Rectangle UnitBounds(string unit)
        {
            Rectangle bounds = Rectangle.Empty;
            for (int i = 0; i < cards.Count && i < boxes.Count; i++)
                if (Unit(cards[i]) == unit)
                    bounds = bounds.IsEmpty ? boxes[i] : Rectangle.Union(bounds, boxes[i]);
            return bounds;
        }

        void DisposeGhost()
        {
            if (dragGhost != null) { dragGhost.Dispose(); dragGhost = null; }
            dragGhostRect = Rectangle.Empty;
        }

        void CaptureGhost()
        {
            DisposeGhost();
            Rectangle bounds = UnitBounds(moving);
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return;
            Bitmap bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            using (Graphics gg = Graphics.FromImage(bmp))
            {
                gg.Clear(Color.Transparent);
                for (int i = 0; i < cards.Count && i < boxes.Count; i++)
                {
                    if (Unit(cards[i]) != moving) continue;
                    Rectangle r = new Rectangle(boxes[i].X - bounds.X, boxes[i].Y - bounds.Y, boxes[i].Width, boxes[i].Height);
                    Draw(gg, cards[i], r);
                    using (Pen pen = new Pen(Theme.Accent, Math.Max(1, Z(1))))
                        gg.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
            }
            dragGhost = bmp;
            dragGhostOffset = new Point(dragStart.X - bounds.X, dragStart.Y - bounds.Y);
        }

        Rectangle GhostRectAt(Point p)
        {
            if (dragGhost == null) return Rectangle.Empty;
            return new Rectangle(p.X - dragGhostOffset.X, p.Y - dragGhostOffset.Y, dragGhost.Width, dragGhost.Height);
        }

        void InvalidateGhost(Rectangle r)
        {
            if (r.IsEmpty) return;
            int m = Z(10);
            Invalidate(Rectangle.Inflate(r, m, m));
        }

        void ScrollWhileDragging(object sender, EventArgs e)
        {
            ScrollableControl page = Parent as ScrollableControl;
            if (page == null || !page.VerticalScroll.Visible) return;
            Point p = page.PointToClient(MousePosition);
            if (!page.ClientRectangle.Contains(p)) return;
            int step = p.Y < Z(24) ? -Z(16) : p.Y >= page.ClientSize.Height - Z(24) ? Z(16) : 0;
            if (step == 0) return;
            Point pos = page.AutoScrollPosition;
            page.AutoScrollPosition = new Point(-pos.X, Math.Max(0, -pos.Y + step));
            dragPos = PointToClient(MousePosition);
            drop = HitDrop(dragPos);
            Invalidate();
        }

        static string Unit(Card c)
        {
            switch (c.Key)
            {
                case "cpuapps": return "cpu";
                case "memapps": return "ram";
                case "vramapps": return "gpu0";
                case "ioapps": return "disk";
                case "netapps": return "net";
                default: return c.Key;
            }
        }

        string HitUnit(Point p, bool header)
        {
            if (OverviewOrder == null) return null;
            for (int i = 0; i < boxes.Count; i++)
                if (boxes[i].Contains(p) && (!header || p.Y < boxes[i].Top + HeaderH))
                    return Unit(cards[i]);
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            moving = HitUnit(e.Location, true);
            if (moving == null) return;
            dragStart = dragPos = e.Location;
            Size s = SystemInformation.DragSize;
            dragThreshold = new Rectangle(e.X - s.Width / 2, e.Y - s.Height / 2, s.Width, s.Height);
            Capture = true;
        }

        void CancelMove()
        {
            if (moving == null) return;
            if (scrollTimer != null) { scrollTimer.Dispose(); scrollTimer = null; }
            DisposeGhost();
            moving = null;
            drop = null;
            dragging = false;
            Capture = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (scrollTimer != null) { scrollTimer.Dispose(); scrollTimer = null; }
                DisposeGhost();
            }
            base.Dispose(disposing);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) CancelMove();
        }

        internal void SetOrder(string order)
        {
            OverviewOrder = order;
            layoutGroups = null;
            Relayout();
            Invalidate();
            if (OrderChanged != null) OrderChanged(order);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (moving == null || e.Button != MouseButtons.Left) { base.OnMouseUp(e); return; }
            string from = moving;
            DropTarget dt = dragging ? HitDrop(e.Location) : null;
            CancelMove();
            if (dt == null) return;
            List<List<string>> cols = VisualColumns();
            if (IsNoOpDrop(cols, from, dt.Unit, dt.After)) return;
            for (int c = cols.Count - 1; c >= 0; c--)
            {
                cols[c].Remove(from);
                if (cols[c].Count == 0) cols.RemoveAt(c);
            }
            for (int c = 0; c < cols.Count; c++)
            {
                int idx = cols[c].IndexOf(dt.Unit);
                if (idx < 0) continue;
                cols[c].Insert(dt.After ? idx + 1 : idx, from);
                break;
            }
            List<string> parts = new List<string>();
            foreach (List<string> col in cols)
                if (col.Count > 0) parts.Add(string.Join(",", col.ToArray()));
            SetOrder(string.Join("|", parts.ToArray()));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (moving != null && (dragging || !dragThreshold.Contains(e.Location)))
            {
                bool started = false;
                if (!dragging)
                {
                    dragging = true;
                    started = true;
                    CaptureGhost();
                    scrollTimer = new System.Windows.Forms.Timer { Interval = 40 };
                    scrollTimer.Tick += ScrollWhileDragging;
                    scrollTimer.Start();
                }
                SetHover(null);
                dragPos = e.Location;
                DropTarget next = HitDrop(e.Location);
                if (started || !SameDrop(next, drop)) Invalidate();
                else
                {
                    InvalidateGhost(dragGhostRect);
                    InvalidateGhost(GhostRectAt(dragPos));
                }
                drop = next;
                Cursor = Cursors.SizeAll;
                return;
            }
            Meter m = MeterAt(e.Location);
            Cursor want = HitUnit(e.Location, true) != null ? Cursors.SizeAll :
                m != null && m.Tag != null ? Cursors.Hand : Cursors.Default;
            if (Cursor != want) Cursor = want;
            SetHover(e.Location);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHover(null);
        }

        // ---- hover readout over graphs, activity strips and per-core bars ----

        Point? hover;
        Rectangle overlay;   // where the last readout was drawn

        public Point? HoverPoint { get { return hover; } }

        public void SetHover(Point? p)
        {
            Rectangle was = overlay;
            hover = p;
            HoverInfo h = p.HasValue ? HoverAt(p.Value) : null;
            if (h == null && was.IsEmpty) return;
            overlay = Rectangle.Empty;
            if (!was.IsEmpty) Invalidate(was);
            if (h != null) { Invalidate(h.Area); Invalidate(ReadoutBox(h)); }
        }

        public sealed class HoverInfo
        {
            public Rectangle Area;         // the graph, strip or bars
            public int GuideX = -1;        // a vertical guide line here (graphs, strips)
            public List<Span> Lines = new List<Span>();   // one readout line each
            public Point At;
        }

        static string Ago(double s)
        {
            if (s < 0.05) return "now";
            if (s < 10) return s.ToString("0.0", CultureInfo.InvariantCulture) + " s ago";
            if (s < 120) return s.ToString("0", CultureInfo.InvariantCulture) + " s ago";
            return Fmt.Span(TimeSpan.FromSeconds(s)) + " ago";
        }

        static string Value(Card c, float v)
        {
            if (float.IsNaN(v)) return "–";
            string f = c.GraphFormat;
            if (f == "" ) f = c.GraphScale <= 0 ? "rate" : "%";
            return f == "rate" ? Fmt.Rate(v) : v.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + "%";
        }

        // What is under a point, or null.
        public HoverInfo HoverAt(Point p)
        {
            for (int i = 0; i < cards.Count && i < boxes.Count; i++)
            {
                Rectangle r = boxes[i];
                if (!r.Contains(p)) continue;
                Card c = cards[i];
                int x = r.X + Inset, w = r.Width - 2 * Inset;
                HoverInfo h = new HoverInfo { At = p };
                if (c.Graph != null)
                {
                    Rectangle gr = new Rectangle(x, r.Y + HeaderH + Z(4), w, GraphH);
                    if (gr.Contains(p) && c.Graph.Count > 0)
                    {
                        float step = (float)gr.Width / (History.Length - 1);
                        float x0 = gr.Right - (c.Graph.Count - 1) * step;
                        int k = (int)Math.Round((p.X - x0) / step);
                        if (k < 0) return null;   // left of the first point: no data yet
                        k = Math.Min(c.Graph.Count - 1, k);
                        h.Area = gr;
                        h.GuideX = (int)Math.Round(x0 + k * step);
                        string l1 = c.GraphLabel.Length > 0 ? c.GraphLabel : c.Title;
                        h.Lines.Add(new Span(l1 + "  " + Value(c, c.Graph[k]), c.GraphColor ?? c.Accent, true));
                        if (c.Graph2 != null && k < c.Graph2.Count)
                            h.Lines.Add(new Span((c.Graph2Label.Length > 0 ? c.Graph2Label : "") + "  " + Value(c, c.Graph2[k]), c.Graph2Color, true));
                        h.Lines.Add(new Span(Ago((c.Graph.Count - 1 - k) * c.GraphTickS), Theme.SubText));
                        return h;
                    }
                }
                int y = MetersTop(c, r) + c.Meters.Count * MeterH;
                foreach (Line l in c.Lines)
                {
                    int lh = LineH(l);
                    Rectangle lr = new Rectangle(x, y, w, lh);
                    y += lh;
                    if (!lr.Contains(p) || l.Spans != null) continue;
                    h.Area = lr;
                    if (l.Bars != null)
                    {
                        if (l.Bars.Length == 0) return null;
                        int gap = Math.Max(1, Z(1));
                        float bw = (lr.Width - gap * (l.Bars.Length - 1)) / (float)l.Bars.Length;
                        int k = Math.Max(0, Math.Min(l.Bars.Length - 1, (int)((p.X - lr.X) / (bw + gap))));
                        h.Lines.Add(new Span("core #" + k + "  " + l.Bars[k].ToString("0", CultureInfo.InvariantCulture) + "%", l.Bars[k] >= 90 ? Theme.Warn : Theme.Cpu, true));
                        return h;
                    }
                    long[] a = l.Up ?? l.Down;
                    if (a == null || a.Length == 0) return null;
                    int px = Math.Max(0, Math.Min(lr.Width - 1, p.X - lr.X));
                    int from = px * a.Length / lr.Width, to = Math.Max(from + 1, (px + 1) * a.Length / lr.Width);
                    long up = 0, down = 0;
                    for (int t = from; t < to && t < a.Length; t++)
                    {
                        if (l.Up != null && t < l.Up.Length && l.Up[t] > up) up = l.Up[t];
                        if (l.Down != null && t < l.Down.Length && l.Down[t] > down) down = l.Down[t];
                    }
                    h.GuideX = p.X;
                    string per = (l.TickS * 1000).ToString("0", CultureInfo.InvariantCulture) + " ms";
                    if (l.Up != null) h.Lines.Add(new Span(l.UpLabel + "  " + Fmt.Bytes(up) + "  (" + Fmt.Rate(up / l.TickS) + ")", up > 0 ? Theme.Read : Theme.SubText, true));
                    if (l.Down != null) h.Lines.Add(new Span(l.DownLabel + "  " + Fmt.Bytes(down) + "  (" + Fmt.Rate(down / l.TickS) + ")", down > 0 ? Theme.Write : Theme.SubText, true));
                    h.Lines.Add(new Span(per + " · " + Ago((a.Length - 1 - from) * l.TickS), Theme.SubText));
                    return h;
                }
                return null;
            }
            return null;
        }

        Rectangle ReadoutBox(HoverInfo h)
        {
            int pad = Z(6), lh = TextH, wMax = 0;
            using (Graphics g = CreateGraphics())
                foreach (Span s in h.Lines) wMax = Math.Max(wMax, TextRenderer.MeasureText(g, s.Text, s.Bold ? boldFont : textFont, Size.Empty, Plain).Width);
            Size size = new Size(wMax + 2 * pad, h.Lines.Count * lh + 2 * pad);
            int x = h.At.X + Z(14), y = h.At.Y + Z(16);
            if (x + size.Width > ClientSize.Width) x = h.At.X - Z(10) - size.Width;
            if (y + size.Height > ClientSize.Height) y = h.At.Y - Z(10) - size.Height;
            return new Rectangle(Math.Max(0, x), Math.Max(0, y), size.Width, size.Height);
        }

        void DrawHover(Graphics g)
        {
            if (!hover.HasValue) return;
            HoverInfo h = HoverAt(hover.Value);
            if (h == null) { overlay = Rectangle.Empty; return; }
            if (h.GuideX >= 0)
                using (Pen p = new Pen(Color.FromArgb(160, Theme.Text)))
                    g.DrawLine(p, h.GuideX, h.Area.Y, h.GuideX, h.Area.Bottom - 1);
            Rectangle box = ReadoutBox(h);
            using (SolidBrush b = new SolidBrush(Theme.Bar)) g.FillRectangle(b, box);
            using (Pen p = new Pen(Theme.Line)) g.DrawRectangle(p, box.X, box.Y, box.Width - 1, box.Height - 1);
            int y = box.Y + Z(6);
            foreach (Span s in h.Lines)
            {
                TextRenderer.DrawText(g, s.Text, s.Bold ? boldFont : textFont, new Point(box.X + Z(6), y), s.Color, Plain);
                y += TextH;
            }
            overlay = Rectangle.Union(box, h.Area);
        }

        // The groups in order, each a column when they all fit; otherwise whole groups go to the
        // shortest column.
        public void Relayout()
        {
            int cols, want = FitHeight > 0 ? ColumnsThatFit(ClientSize.Width, FitHeight) : 0;
            Rectangle[] at = new Rectangle[cards.Count];
            int total = Measure(ClientSize.Width, at, out cols, want, FitHeight);
            boxes.Clear();
            boxes.AddRange(at);
            if (Height != total) Height = total;
        }

        public int ColumnCount { get { int c = 0; foreach (Rectangle r in boxes) if (!r.IsEmpty && r.Y == Pad) c++; return c; } }

        // Each group's cards, in order of first appearance.
        List<List<int>> layoutGroups;
        List<List<int>> Groups()
        {
            if (layoutGroups != null) return layoutGroups;
            List<int> order = new List<int>();
            Dictionary<int, List<int>> groups = new Dictionary<int, List<int>>();
            for (int k = 0; k < cards.Count; k++)
            {
                List<int> g;
                if (!groups.TryGetValue(cards[k].Group, out g)) { groups[cards[k].Group] = g = new List<int>(); order.Add(cards[k].Group); }
                g.Add(k);
            }
            List<List<int>> result = order.ConvertAll(delegate(int o) { return groups[o]; });
            if (string.IsNullOrEmpty(OverviewOrder)) return layoutGroups = result;

            // Explicit column layout ("cpu,net|gpu0|disk"): each '|'-separated segment is a column.
            if (OverviewOrder.IndexOf('|') >= 0)
            {
                Dictionary<string, List<int>> colUnits = new Dictionary<string, List<int>>();
                Dictionary<string, int> defaultCol = new Dictionary<string, int>();
                for (int j = 0; j < result.Count; j++)
                    foreach (int i in result[j])
                    {
                        string key = Unit(cards[i]);
                        if (!colUnits.ContainsKey(key)) { colUnits[key] = new List<int>(); defaultCol[key] = j; }
                        colUnits[key].Add(i);
                    }
                List<List<int>> custom = new List<List<int>>();
                HashSet<string> placed = new HashSet<string>();
                foreach (string part in OverviewOrder.Split('|'))
                {
                    List<int> col = new List<int>();
                    foreach (string key in part.Split(','))
                    {
                        if (key.Length == 0 || !colUnits.ContainsKey(key) || !placed.Add(key)) continue;
                        col.AddRange(colUnits[key]);
                    }
                    if (col.Count > 0) custom.Add(col);
                }
                foreach (KeyValuePair<string, List<int>> kv in colUnits)
                {
                    if (placed.Contains(kv.Key)) continue;
                    if (custom.Count == 0) custom.Add(new List<int>());
                    int idx = Math.Max(0, Math.Min(custom.Count - 1, defaultCol[kv.Key]));
                    custom[idx].AddRange(kv.Value);
                }
                return layoutGroups = custom;
            }

            // Legacy flat swap order: preserve the default number of units in each column group.
            // are skipped and newly detected devices take their default slots.
            Dictionary<string, List<int>> units = new Dictionary<string, List<int>>();
            List<List<string>> slots = new List<List<string>>();
            foreach (List<int> group in result)
            {
                List<string> row = new List<string>();
                slots.Add(row);
                foreach (int i in group)
                {
                    string key = Unit(cards[i]);
                    if (!units.ContainsKey(key)) { units[key] = new List<int>(); row.Add(key); }
                    units[key].Add(i);
                }
            }
            List<string> saved = new List<string>();
            foreach (string key in OverviewOrder.Split(','))
                if (units.ContainsKey(key) && !saved.Contains(key)) saved.Add(key);
            int next = 0;
            for (int j = 0; j < result.Count; j++)
            {
                result[j].Clear();
                foreach (string key in slots[j])
                    result[j].AddRange(units[saved.Contains(key) ? saved[next++] : key]);
            }
            return layoutGroups = result;
        }

        // Lays the cards out for a width at the current zoom: their boxes (when at is given), the
        // columns used, and the total height. columns 0 or up to one per group: each group a column
        // when they all fit, else whole groups to the shortest column. More: the cards flow in order,
        // a column at a time, each filled up to limit before the next.
        int Measure(int clientWidth, Rectangle[] at, out int cols, int columns, int limit)
        {
            int pad = Pad, width = Math.Max(MinColumn + 2 * pad, clientWidth);
            List<List<int>> groups = Groups();
            int max = MaxColumns(clientWidth);
            bool flow = columns > groups.Count && columns <= max && limit > 0;
            cols = flow ? columns : Math.Max(1, Math.Min(Math.Max(1, groups.Count), max));
            int cw = (width - pad * (cols + 1)) / cols;
            int[] colY = new int[cols];
            for (int i = 0; i < cols; i++) colY[i] = pad;
            if (flow)
            {
                // balance: the lowest column height at which the cards still fit in these columns
                // units that never split: a card and its "by app" card below it
                List<List<int>> units = new List<List<int>>();
                List<int> unitH = new List<int>();
                foreach (List<int> g in groups)
                    for (int i = 0; i < g.Count; i++)
                    {
                        int h = HeightOf(cards[g[i]], cw);
                        bool attach = i > 0 && cards[g[i]].Key != null && cards[g[i]].Key.EndsWith("apps", StringComparison.Ordinal)
                            && Unit(cards[g[i]]) == Unit(cards[g[i - 1]]);
                        if (attach) { units[units.Count - 1].Add(g[i]); unitH[unitH.Count - 1] += h + pad; }
                        else { units.Add(new List<int> { g[i] }); unitH.Add(h); }
                    }
                // balance: the lowest column height at which the units still fit in these columns
                int lo = 0, hi = limit;
                foreach (int h in unitH) lo = Math.Max(lo, pad + h + pad);
                if (lo <= hi)
                {
                    while (lo < hi)
                    {
                        int mid = (lo + hi) / 2, used = 1, y = pad;
                        foreach (int h in unitH)
                        {
                            if (y > pad && y + h > mid) { used++; y = pad; }
                            y += h + pad;
                        }
                        if (used <= cols) hi = mid; else lo = mid + 1;
                    }
                    limit = lo;
                }
                int col = 0;
                for (int u = 0; u < units.Count; u++)
                {
                    if (colY[col] > pad && colY[col] + unitH[u] > limit && col < cols - 1) col++;
                    foreach (int k in units[u])
                    {
                        int h = HeightOf(cards[k], cw);
                        if (at != null) at[k] = new Rectangle(pad + col * (cw + pad), colY[col], cw, h);
                        colY[col] += h + pad;
                    }
                }
            }
            else
                for (int gi = 0; gi < groups.Count; gi++)
                {
                    int best = 0;
                    if (cols >= groups.Count) best = gi;
                    else for (int i = 1; i < cols; i++) if (colY[i] < colY[best]) best = i;
                    foreach (int k in groups[gi])
                    {
                        int h = HeightOf(cards[k], cw);
                        if (at != null) at[k] = new Rectangle(pad + best * (cw + pad), colY[best], cw, h);
                        colY[best] += h + pad;
                    }
                }
            int total = pad;
            foreach (int y in colY) total = Math.Max(total, y);
            return total;
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            Relayout();
        }

        int Inset { get { return Z(8); } }
        int HeaderH { get { return Z(25); } }
        int GraphH { get { return Z(38); } }
        int FactH { get { return Z(16); } }
        int MeterH { get { return Z(22); } }
        int TextH { get { return Z(16); } }
        int StripH { get { return Z(26); } }
        int BarsH { get { return Z(18); } }

        int LineH(Line l) { return l.Spans != null ? TextH : l.Bars != null ? BarsH : StripH; }

        int HeightOf(Card c, int width)
        {
            int h = HeaderH + Z(4);
            if (c.Graph != null) h += GraphH + Z(4);
            if (c.Facts.Count > 0) h += Rows(c.Facts.Count, width) * FactH + Z(3);
            h += c.Meters.Count * MeterH;
            foreach (Line l in c.Lines) h += LineH(l);
            if (c.Graph == null && c.Facts.Count == 0 && c.Meters.Count == 0 && c.Lines.Count == 0) h += TextH * 2;
            return h + Z(5);
        }

        int FactCols(int width) { return width >= Z(420) ? 3 : 2; }
        int Rows(int n, int width) { return (n + FactCols(width) - 1) / FactCols(width); }

        int MetersTop(Card c, Rectangle r)
        {
            int y = r.Y + HeaderH + Z(4);
            if (c.Graph != null) y += GraphH + Z(4);
            if (c.Facts.Count > 0) y += Rows(c.Facts.Count, r.Width) * FactH + Z(3);
            return y;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            for (int i = 0; i < cards.Count && i < boxes.Count; i++)
                if (boxes[i].IntersectsWith(e.ClipRectangle)) Draw(g, cards[i], boxes[i]);
            DrawHover(g);
            if (dragging)
            {
                Rectangle movingBounds = UnitBounds(moving);
                if (!movingBounds.IsEmpty && (dragGhost == null || dragGhost.Size != movingBounds.Size))
                    CaptureGhost();
                using (SolidBrush dim = new SolidBrush(Color.FromArgb(165, Theme.Back)))
                using (Pen srcPen = new Pen(Theme.SubText, Math.Max(1, Z(1))) { DashStyle = DashStyle.Dash })
                {
                    for (int i = 0; i < boxes.Count; i++)
                    {
                        if (Unit(cards[i]) != moving) continue;
                        g.FillRectangle(dim, boxes[i]);
                        Rectangle r = Rectangle.Inflate(boxes[i], -1, -1);
                        g.DrawRectangle(srcPen, r);
                    }
                }
                if (drop != null)
                {
                    int barH = Math.Max(2, Z(3));
                    int dot = Math.Max(4, Z(6));
                    int y = drop.LineY - barH / 2;
                    using (SolidBrush bar = new SolidBrush(Theme.Accent))
                    {
                        g.FillRectangle(bar, drop.LineX, y, drop.LineW, barH);
                        g.FillEllipse(bar, drop.LineX - dot / 2, drop.LineY - dot / 2, dot, dot);
                        g.FillEllipse(bar, drop.LineX + drop.LineW - dot / 2, drop.LineY - dot / 2, dot, dot);
                    }
                }
                if (dragGhost != null && !movingBounds.IsEmpty)
                {
                    Rectangle gr = GhostRectAt(dragPos);
                    dragGhostRect = gr;
                    int sx = Z(4), sy = Z(5);
                    using (SolidBrush shadow = new SolidBrush(Color.FromArgb(120, Color.Black)))
                        for (int i = 0; i < boxes.Count; i++)
                            if (Unit(cards[i]) == moving)
                                g.FillRectangle(shadow, gr.X + (boxes[i].X - movingBounds.X) + sx,
                                    gr.Y + (boxes[i].Y - movingBounds.Y) + sy, boxes[i].Width, boxes[i].Height);
                    ColorMatrix cm = new ColorMatrix { Matrix33 = 0.78f };
                    using (ImageAttributes ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                        g.DrawImage(dragGhost, gr, 0, 0, dragGhost.Width, dragGhost.Height, GraphicsUnit.Pixel, ia);
                    }
                }
            }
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
            if (OverviewOrder != null)
            {
                using (Brush grip = new SolidBrush(Theme.SubText))
                    for (int i = 0; i < 6; i++)
                        g.FillRectangle(grip, x + Z(i % 2 * 4), r.Y + HeaderH / 2 + Z(i / 2 * 4 - 5), Z(2), Z(2));
                x += Z(12);
            }
            int ty = r.Y + (HeaderH - TextRenderer.MeasureText(g, "X", titleFont, Size.Empty, Plain).Height) / 2;
            Size bigSize = c.Big.Length > 0 ? TextRenderer.MeasureText(g, c.Big, bigFont, Size.Empty, Plain) : Size.Empty;
            Size noteSize = c.Big.Length > 0 && c.BigNote.Length > 0 ? TextRenderer.MeasureText(g, " " + c.BigNote, subFont, Size.Empty, Plain) : Size.Empty;
            int right = r.Right - Inset;
            if (noteSize.Width > 0) { TextRenderer.DrawText(g, " " + c.BigNote, subFont, new Point(right - noteSize.Width, ty + 1), Theme.SubText, Plain); right -= noteSize.Width; }
            if (bigSize.Width > 0) { TextRenderer.DrawText(g, c.Big, bigFont, new Point(right - bigSize.Width, ty - Z(1)), c.BigColor, Plain); right -= bigSize.Width + Z(8); }
            string title = c.Title.ToUpperInvariant();
            Size ts = TextRenderer.MeasureText(g, title, titleFont, Size.Empty, Plain);
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(x, ty, right - x, ts.Height), c.Accent, Plain | TextFormatFlags.EndEllipsis);
            if (c.Subtitle.Length > 0 && x + ts.Width + Z(8) < right)
                TextRenderer.DrawText(g, c.Subtitle, subFont, new Rectangle(x + ts.Width + Z(8), ty + 1, right - x - ts.Width - Z(8), ts.Height), Theme.SubText,
                                      Plain | TextFormatFlags.EndEllipsis);
            // Only the header needs space for the grip. Match the graph and meter hit boxes.
            x = r.X + Inset;
            int y = r.Y + HeaderH + Z(4);

            if (c.Graph != null)
            {
                DrawGraph(g, c, new Rectangle(x, y, w, GraphH));
                y += GraphH + Z(4);
            }

            if (c.Facts.Count > 0)
            {
                int cols = FactCols(r.Width), gap = Z(14), fw = (w - gap * (cols - 1)) / cols;
                for (int i = 0; i < c.Facts.Count; i++)
                {
                    Fact f = c.Facts[i];
                    // column-major: read down, then across
                    int rows = Rows(c.Facts.Count, r.Width), col = i / rows, row = i % rows;
                    Rectangle cell = new Rectangle(x + col * (fw + gap), y + row * FactH, fw, FactH);
                    Size vs = TextRenderer.MeasureText(g, f.Value, boldFont, Size.Empty, Plain);
                    TextRenderer.DrawText(g, f.Value, boldFont, new Point(cell.Right - vs.Width, cell.Y), f.Color, Plain);
                    TextRenderer.DrawText(g, f.Label, textFont, new Rectangle(cell.X, cell.Y, Math.Max(0, cell.Width - vs.Width - Z(6)), FactH), Theme.SubText, Plain | TextFormatFlags.EndEllipsis);
                }
                y += Rows(c.Facts.Count, r.Width) * FactH + Z(3);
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
            TextRenderer.DrawText(g, m.Label, textFont, new Rectangle(r.X, r.Y + Z(1), Math.Max(0, r.Width - ts.Width - Z(8)), TextH), text, Plain | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, m.Text, boldFont, new Point(r.Right - ts.Width, r.Y + Z(1)), m.Dim ? Theme.Dim : (m.Color == Theme.Warn || m.Color == Theme.Bad ? m.Color : Theme.Text), Plain);
            if (!m.Fraction.HasValue) return;
            Rectangle track = new Rectangle(r.X, r.Y + Z(18), r.Width, Math.Max(2, Z(2)));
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
            int h = r.Height - Z(4), gap = Math.Max(1, Z(1));
            float bw = (r.Width - gap * (bars.Length - 1)) / (float)bars.Length;
            using (SolidBrush track = new SolidBrush(Theme.Track))
            using (SolidBrush fill = new SolidBrush(Theme.Accent))
            using (SolidBrush hot = new SolidBrush(Theme.Warn))
                for (int i = 0; i < bars.Length; i++)
                {
                    float bx = r.X + i * (bw + gap);
                    g.FillRectangle(track, bx, r.Y + Z(2), Math.Max(1, bw), h);
                    float v = Math.Max(0, Math.Min(100, bars[i])) / 100f;
                    float bh = Math.Max(v > 0 ? 1 : 0, h * v);
                    g.FillRectangle(v >= 0.9f ? hot : fill, bx, r.Y + Z(2) + h - bh, Math.Max(1, bw), bh);
                }
        }

        // The last 60 s at 100 ms: one column per pixel (the busiest tick it covers), reads/downloads
        // up from the middle, writes/uploads down. Log scale, so small bursts still show beside big ones.
        void DrawStrip(Graphics g, Line l, Rectangle r)
        {
            Rectangle area = new Rectangle(r.X, r.Y + Z(1), r.Width, r.Height - Z(3));
            using (SolidBrush b = new SolidBrush(Theme.Back)) g.FillRectangle(b, area);
            int mid = l.Down != null ? area.Y + area.Height / 2 : area.Bottom;
            using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, area.X, mid, area.Right - 1, mid);
            long peak = 1;
            foreach (long[] a in new[] { l.Up, l.Down }) if (a != null) foreach (long v in a) if (v > peak) peak = v;
            double logPeak = Math.Log(1 + peak / 1024.0);
            int half = l.Down != null ? area.Height / 2 - 1 : area.Height - 1;
            using (Pen up = new Pen(Theme.Read))
            using (Pen down = new Pen(Theme.Write))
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
            LineOf(g, c.Graph, r, scale, c.GraphColor ?? c.Accent, true);
            g.SmoothingMode = SmoothingMode.None;
        }

        void LineOf(Graphics g, History h, Rectangle r, float scale, Color color, bool fill)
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
            using (Pen p = new Pen(color, Theme.Scale * 1.2f * zoom)) g.DrawLines(p, pts.ToArray());
        }
    }
}
