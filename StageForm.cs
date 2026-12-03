using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PhoneStage
{
    internal sealed class StageForm : Form
    {
        private sealed class Tile
        {
            public LayoutSetting Setting;
            public Rectangle Area, Tag;
            public bool Playing;
            public ScreenStreamFeed Feed;
            public string Status;
        }

        private readonly Dictionary<IntPtr, IntPtr> thumbnails = new Dictionary<IntPtr, IntPtr>();
        private readonly Dictionary<Uri, ScreenStreamFeed> feeds = new Dictionary<Uri, ScreenStreamFeed>();
        private readonly List<Tile> tiles = new List<Tile>();
        private readonly Dictionary<int, Font> tagFonts = new Dictionary<int, Font>();
        private readonly Timer timer = new Timer { Interval = 700 };
        private readonly Timer frameTimer = new Timer { Interval = 50 };
        private List<Slot> slots = new List<Slot>();
        private int tagSize = LayoutSetting.DefaultTagFontSize;
        private bool fullScreen;
        private Rectangle previousBounds;
        private FormWindowState previousState;

        public StageForm()
        {
            Text = "手机同屏演示";
            Icon = Program.AppIcon;
            BackColor = Color.FromArgb(15, 20, 29);
            ForeColor = Color.WhiteSmoke;
            ClientSize = new Size(1200, 675);
            MinimumSize = new Size(570, 340);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            KeyPreview = true;
            timer.Tick += delegate { RenderTiles(); };
            frameTimer.Tick += delegate { Invalidate(); };
            timer.Start();
        }

        public void UpdateSources(IEnumerable<Slot> items, int fontSize = LayoutSetting.DefaultTagFontSize)
        {
            tagSize = fontSize;
            slots = items.Where(item => item.Setting.Included).ToList();
            RenderTiles();
        }

        public bool IsReceivingStream(Uri address)
        {
            ScreenStreamFeed feed;
            return feeds.TryGetValue(address, out feed) && !feed.FrameSize.IsEmpty;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RenderTiles();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            foreach (IntPtr thumbnail in thumbnails.Values) WindowSources.DwmUnregisterThumbnail(thumbnail);
            thumbnails.Clear();
            base.OnHandleDestroyed(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RenderTiles();
        }

        private void RenderTiles()
        {
            if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
            var used = new HashSet<IntPtr>();
            var usedFeeds = new HashSet<Uri>();
            tiles.Clear();

            int columns = slots.Count <= 4 ? Math.Max(1, slots.Count) : (int)Math.Ceiling(Math.Sqrt(slots.Count));
            int rows = Math.Max(1, (slots.Count + columns - 1) / columns);
            int gap = 16;
            int cellWidth = Math.Max(1, (ClientSize.Width - gap * (columns + 1)) / columns);
            int cellHeight = Math.Max(1, (ClientSize.Height - gap * (rows + 1)) / rows);
            int tagHeight = Math.Min(GetTagFont(tagSize).Height + 12, Math.Max(1, cellHeight / 3));

            for (int index = 0; index < slots.Count; index++) {
                Slot slot = slots[index];
                int x = gap + index % columns * (cellWidth + gap);
                int y = gap + index / columns * (cellHeight + gap);
                var cell = new Rectangle(x, y + tagHeight, cellWidth, Math.Max(1, cellHeight - tagHeight));
                var tile = new Tile {
                    Setting = slot.Setting,
                    Area = cell,
                    Tag = new Rectangle(x, y, cellWidth, tagHeight),
                    Status = "等待来源连接",
                };
                WindowSource source = slot.Window;
                if (source != null && !WindowSources.IsMinimized(source.Handle)) {
                    Size size = WindowSources.ClientSize(source.Handle);
                    if (size.Width > 0 && size.Height > 0) {
                        tile.Area = FitFrame(cell, size);
                        tile.Playing = UpdateThumbnail(source.Handle, tile.Area, used);
                    }
                } else {
                    Uri address;
                    if (slot.TryGetStreamAddress(out address)) {
                        if (!feeds.TryGetValue(address, out tile.Feed)) {
                            tile.Feed = new ScreenStreamFeed(address);
                            feeds.Add(address, tile.Feed);
                        }
                        usedFeeds.Add(address);
                        Size size = tile.Feed.FrameSize;
                        if (!size.IsEmpty) tile.Area = FitFrame(cell, size);
                    } else if (source != null) {
                        tile.Status = "来源窗口已最小化，请恢复";
                    }
                }
                tile.Tag = new Rectangle(tile.Area.X, y, tile.Area.Width, tagHeight);
                tiles.Add(tile);
            }

            foreach (IntPtr source in thumbnails.Keys.Where(source => !used.Contains(source)).ToArray()) {
                WindowSources.DwmUnregisterThumbnail(thumbnails[source]);
                thumbnails.Remove(source);
            }
            foreach (Uri address in feeds.Keys.Where(address => !usedFeeds.Contains(address)).ToArray()) {
                feeds[address].Dispose();
                feeds.Remove(address);
            }
            frameTimer.Enabled = feeds.Count > 0;
            Invalidate();
        }

        internal static Rectangle FitFrame(Rectangle bounds, Size size)
        {
            double scale = Math.Min((double)bounds.Width / size.Width, (double)bounds.Height / size.Height);
            int width = Math.Max(1, (int)(size.Width * scale));
            int height = Math.Max(1, (int)(size.Height * scale));
            return new Rectangle(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height);
        }

        private bool UpdateThumbnail(IntPtr handle, Rectangle area, HashSet<IntPtr> used)
        {
            IntPtr thumbnail;
            if (!thumbnails.TryGetValue(handle, out thumbnail)) {
                if (WindowSources.DwmRegisterThumbnail(Handle, handle, out thumbnail) != 0) return false;
                thumbnails[handle] = thumbnail;
            }
            if (!WindowSources.ShowThumbnail(thumbnail, area)) return false;
            used.Add(handle);
            return true;
        }

        private Font GetTagFont(int size)
        {
            Font font;
            if (!tagFonts.TryGetValue(size, out font)) {
                font = new Font("Microsoft YaHei UI", size, FontStyle.Bold);
                tagFonts[size] = font;
            }
            return font;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var centered = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            foreach (Tile tile in tiles) {
                using (var card = new SolidBrush(tile.Setting.TagBackground)) e.Graphics.FillRectangle(card, tile.Tag);
                TextRenderer.DrawText(e.Graphics, tile.Setting.Role, GetTagFont(tagSize),
                    tile.Tag, tile.Setting.TagForeground, centered);
                string message = tile.Status;
                if (tile.Feed != null && tile.Feed.Draw(e.Graphics, tile.Area, out message)) continue;
                if (!tile.Playing)
                    TextRenderer.DrawText(e.Graphics, message, Font, tile.Area, Color.Silver, centered);
            }
            if (tiles.Count == 0)
                TextRenderer.DrawText(e.Graphics, "在控制窗选择画面", GetTagFont(LayoutSetting.DefaultTagFontSize),
                    ClientRectangle, Color.Silver, centered);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F11 || (e.KeyCode == Keys.Escape && fullScreen)) {
                ToggleFullScreen();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private void ToggleFullScreen()
        {
            if (fullScreen) {
                FormBorderStyle = FormBorderStyle.Sizable;
                Bounds = previousBounds;
                WindowState = previousState;
            } else {
                previousState = WindowState;
                previousBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                Rectangle display = Screen.FromControl(this).Bounds;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = display;
            }
            fullScreen = !fullScreen;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) {
                timer.Dispose();
                frameTimer.Dispose();
                foreach (ScreenStreamFeed feed in feeds.Values) feed.Dispose();
                feeds.Clear();
                foreach (Font font in tagFonts.Values) font.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
