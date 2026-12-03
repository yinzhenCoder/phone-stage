using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Serialization;

[assembly: AssemblyTitle("手机同屏")]
[assembly: AssemblyProduct("手机同屏")]
[assembly: AssemblyVersion("1.0.4.0")]
[assembly: AssemblyFileVersion("1.0.4.0")]
[assembly: AssemblyInformationalVersion("1.0.4")]

namespace PhoneStage
{
    internal static class Program
    {
        internal static readonly Icon AppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        [STAThread]
        private static void Main()
        {
            WindowSources.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    public sealed class AppSettings
    {
        public bool ShowAndroidDebug { get; set; }
        public int TagFontSize { get; set; }
        public int Theme { get; set; }
        public int[] CustomPalette { get; set; }
    }

    public sealed class LayoutSetting
    {
        internal const int DefaultTagFontSize = 13;
        internal const int MinTagFontSize = 10;
        internal const int MaxTagFontSize = 42;

        public string Key { get; set; }
        public string Title { get; set; }
        public string Role { get; set; }
        public string Kind { get; set; }
        public bool Included { get; set; }
        public bool Removed { get; set; }
        public string StreamAddress { get; set; }
        public int TagFontSize { get; set; }
        public int TagColorArgb { get; set; }
        public bool UseThemeColor { get; set; }
        public int PaletteSlot { get; set; }
        internal Color AutomaticColor;

        internal int DisplayFontSize
        {
            get { return Math.Min(MaxTagFontSize, Math.Max(MinTagFontSize, TagFontSize == 0 ? DefaultTagFontSize : TagFontSize)); }
        }

        internal Color TagBackground
        {
            get {
                var color = FollowsTheme ? AutomaticColor : Color.FromArgb(TagColorArgb);
                if (color.IsEmpty) return Color.FromArgb(34, 45, 60);
                return Color.FromArgb(color.R, color.G, color.B);
            }
        }

        internal bool FollowsTheme { get { return TagColorArgb == 0 || UseThemeColor; } }

        internal Color TagForeground
        {
            get { return ReadableForeground(TagBackground); }
        }

        internal static Color ReadableForeground(Color color)
        {
            double luminance = 0.2126 * LinearChannel(color.R) + 0.7152 * LinearChannel(color.G) + 0.0722 * LinearChannel(color.B);
            return luminance > 0.179 ? Color.Black : Color.White;
        }

        private static double LinearChannel(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    internal sealed class Slot
    {
        public LayoutSetting Setting;
        public WindowSource Window;

        public bool TryGetStreamAddress(out Uri address)
        {
            return MainForm.TryStreamAddress(Setting.StreamAddress, out address);
        }
    }

    internal sealed class MainForm : Form
    {
        private enum AndroidConnection { WirelessPair, WirelessReconnect, Usb }

        private sealed class StreamCheck
        {
            public DateTime NextCheck;
            public bool Checking;
            public bool HasFrame;
        }

        private readonly Color background = Color.FromArgb(246, 248, 251);
        private readonly Color ink = Color.FromArgb(28, 41, 59);
        private readonly Color mutedInk = Color.FromArgb(80, 101, 129);
        private readonly Color primary = Color.FromArgb(16, 89, 123);
        // Eight colors from each of seaborn's deep, muted, and pastel palettes.
        private static readonly string[] themeNames = { "深柔", "柔和", "浅柔" };
        private static readonly int[][] palettes = {
            new[] { 0x4C72B0, 0xDD8452, 0x55A868, 0xC44E52, 0x8172B3, 0x937860, 0xDA8BC3, 0x64B5CD },
            new[] { 0x4878D0, 0xEE854A, 0x6ACC64, 0xD65F5F, 0x956CB4, 0x8C613C, 0xDC7EC0, 0x82C6E2 },
            new[] { 0xA1C9F4, 0xFFB482, 0x8DE5A1, 0xFF9F9B, 0xD0BBFF, 0xDEBB9B, 0xFAB0E4, 0xB9F2F0 },
        };
        private readonly Random colors = new Random();
        private readonly Font inputFont = new Font("Microsoft YaHei UI", 12);
        private readonly DataGridView grid = new DataGridView();
        private readonly Label status = new Label();
        private readonly Button launch = new Button();
        private readonly Button openUsb = new Button();
        private readonly Button installStream = new Button();
        private readonly Button identifyStream = new Button();
        private readonly Button openStream = new Button();
        private readonly Button quickAddStream = new Button();
        private readonly Button addStream = new Button();
        private readonly ContextMenuStrip settingsMenu = new ContextMenuStrip();
        private readonly ComboBox streamUrl = new ComboBox { AccessibleName = "ScreenStream 观看地址，可输入 IP 末位或完整地址" };
        private readonly List<Uri> streamAddresses = new List<Uri>();
        private readonly Dictionary<Uri, StreamCheck> streamChecks = new Dictionary<Uri, StreamCheck>();
        private readonly HashSet<IntPtr> sizingViewers = new HashSet<IntPtr>();
        private const int ScreenStreamPort = 8080;
        private readonly Label streamStatus = new Label();
        private IntPtr lastStreamWindow;
        private Uri lastOpenedStreamAddress;
        private readonly Button moveUp = new Button();
        private readonly Button moveDown = new Button();
        private readonly Button remove = new Button();
        private readonly Button tagColor = new Button();
        private readonly NumericUpDown tagSize = new NumericUpDown {
            Minimum = LayoutSetting.MinTagFontSize, Maximum = LayoutSetting.MaxTagFontSize,
            Value = LayoutSetting.DefaultTagFontSize, Width = 86,
        };
        private readonly Button pair = new Button();
        private readonly Button reconnect = new Button();
        private readonly TextBox pairingCode = new TextBox { Width = 122, MaxLength = 6, UseSystemPasswordChar = true };
        private readonly TextBox pairingAddress = new TextBox { Width = 248 };
        private readonly Label androidStatus = new Label();
        private readonly Dictionary<string, Process> androidWindows = new Dictionary<string, Process>(StringComparer.OrdinalIgnoreCase);
        private readonly Timer timer = new Timer { Interval = 1500 };
        private readonly List<Slot> slots = new List<Slot>();
        private readonly Dictionary<string, LayoutSetting> removedSlots = new Dictionary<string, LayoutSetting>(StringComparer.OrdinalIgnoreCase);
        private readonly XmlSerializer serializer = new XmlSerializer(typeof(List<LayoutSetting>));
        private readonly XmlSerializer settingsSerializer = new XmlSerializer(typeof(AppSettings));
        private readonly string layoutPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneStage", "layout-v3.xml");
        private StageForm stage;
        private Control pairingFields;
        private AppSettings preferences = new AppSettings { TagFontSize = LayoutSetting.DefaultTagFontSize };
        private bool populating;
        private bool layoutSaved = true;

        public MainForm()
        {
            SuspendLayout();
            Text = "手机同屏 v1.0.4";
            Icon = Program.AppIcon;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(990, 650);
            MinimumSize = new Size(885, 585);
            BackColor = background;
            ForeColor = ink;
            Font = new Font("Microsoft YaHei UI", 10);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;

            var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int row = 0; row < 6; row++) page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(page);

            var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            StyleButton(launch, "打开演示窗口", true);
            launch.Click += delegate { OpenStage(); };
            tools.Controls.Add(launch);
            StyleButton(openUsb, "USB 投屏", false);
            openUsb.Click += async delegate { await ConnectAndroid(AndroidConnection.Usb); };
            tools.Controls.Add(openUsb);
            var add = new Button();
            StyleButton(add, "添加其他窗口", false);
            add.Click += delegate { PickWindows(); };
            tools.Controls.Add(add);
            var refresh = new Button();
            StyleButton(refresh, "刷新", false);
            refresh.Click += delegate { grid.EndEdit(); RefreshSources(true); };
            tools.Controls.Add(refresh);
            var settings = new Button();
            StyleButton(settings, "设置", false);
            var debug = new ToolStripMenuItem("显示安卓调试投屏") { CheckOnClick = true };
            var themes = new ToolStripMenuItem("色卡主题");
            for (int index = 0; index < themeNames.Length; index++) {
                int theme = index;
                var item = new ToolStripMenuItem(themeNames[index]);
                item.Click += delegate { ChangeTheme(theme); };
                themes.DropDownItems.Add(item);
            }
            var customTheme = new ToolStripMenuItem("自定义色卡");
            customTheme.Click += delegate { ChangeTheme(palettes.Length); };
            themes.DropDownItems.Add(customTheme);
            var editPalette = new ToolStripMenuItem("编辑自定义色卡…");
            editPalette.Click += delegate { EditCustomPalette(); };
            themes.DropDownItems.Add(editPalette);
            settingsMenu.Opening += delegate {
                for (int index = 0; index <= palettes.Length; index++)
                    ((ToolStripMenuItem)themes.DropDownItems[index]).Checked = (index == preferences.Theme);
                customTheme.Enabled = preferences.CustomPalette != null;
            };
            settingsMenu.Items.Add(themes);
            settingsMenu.Items.Add(debug);
            settings.Click += delegate { settingsMenu.Show(settings, new Point(0, settings.Height)); };
            tools.Controls.Add(settings);
            page.Controls.Add(tools, 0, 0);
            AddPairingControls(page);
            AddStreamControls(page);

            SetUpGrid();
            page.Controls.Add(grid, 0, 6);

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            status.Dock = DockStyle.Fill;
            status.AutoSize = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.ForeColor = mutedInk;
            footer.Controls.Add(status, 0, 1);
            footer.SetColumnSpan(status, 2);

            var tagControls = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1 };
            tagControls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tagControls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tagControls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tagControls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tagControls.Controls.Add(new Label { Text = "全局标签字号", AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, 8, 0) }, 0, 0);
            tagSize.AccessibleName = "所有角色的标签字号";
            tagSize.Font = inputFont;
            tagSize.Anchor = AnchorStyles.Left;
            tagSize.Margin = new Padding(0, 0, 12, 0);
            tagControls.Controls.Add(tagSize, 1, 0);
            StyleButton(tagColor, "色块颜色", false);
            tagColor.Anchor = AnchorStyles.Left;
            tagColor.Margin = Padding.Empty;
            tagColor.UseVisualStyleBackColor = false;
            tagColor.Click += delegate { PickTagColor(); };
            tagControls.Controls.Add(tagColor, 2, 0);
            footer.Controls.Add(tagControls, 0, 0);

            var ordering = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            StyleButton(moveUp, "上移", false);
            moveUp.Click += delegate { MoveSelected(-1); };
            ordering.Controls.Add(moveUp);
            StyleButton(moveDown, "下移", false);
            moveDown.Click += delegate { MoveSelected(1); };
            ordering.Controls.Add(moveDown);
            StyleButton(remove, "移除所选", false);
            remove.Click += delegate { RemoveSelected(); };
            ordering.Controls.Add(remove);
            footer.Controls.Add(ordering, 1, 0);
            page.Controls.Add(footer, 0, 7);
            LoadLayout();
            LoadPreferences();
            ApplyPalette();
            debug.Checked = preferences.ShowAndroidDebug;
            SetAndroidDebugVisibility();
            debug.CheckedChanged += delegate {
                preferences.ShowAndroidDebug = debug.Checked;
                SetAndroidDebugVisibility();
                SavePreferences();
            };
            tagSize.Value = preferences.TagFontSize;
            tagSize.ValueChanged += delegate {
                preferences.TagFontSize = (int)tagSize.Value;
                SavePreferences();
                if (stage != null) stage.UpdateSources(slots, preferences.TagFontSize);
            };
            ResumeLayout();
            LoadStreamAddresses();
            RefreshSources(true);
            timer.Tick += delegate { if (!grid.IsCurrentCellInEditMode) RefreshSources(false); };
            timer.Start();
        }

        private void SetAndroidDebugVisibility()
        {
            bool visible = preferences.ShowAndroidDebug;
            openUsb.Visible = pairingFields.Visible = androidStatus.Visible = visible;
            identifyStream.Visible = visible;
        }

        private int[] ActivePalette
        {
            get { return preferences.Theme == palettes.Length ? preferences.CustomPalette : palettes[preferences.Theme]; }
        }

        private static Color PaletteColor(int rgb)
        {
            return Color.FromArgb(unchecked((int)0xFF000000) | (rgb & 0xFFFFFF));
        }

        private void ApplyPalette()
        {
            foreach (Slot slot in slots) AssignPaletteColor(slot.Setting);
        }

        private void AssignPaletteColor(LayoutSetting setting)
        {
            int[] palette = ActivePalette;
            if (setting.PaletteSlot < 1 || setting.PaletteSlot > palette.Length) {
                var counts = new int[palette.Length];
                foreach (Slot slot in slots) {
                    int position = slot.Setting.PaletteSlot - 1;
                    if (slot.Setting.FollowsTheme && position >= 0 && position < counts.Length) counts[position]++;
                }
                int minimum = counts.Min();
                int[] available = Enumerable.Range(0, counts.Length).Where(index => counts[index] == minimum).ToArray();
                setting.PaletteSlot = available[colors.Next(available.Length)] + 1;
            }
            setting.AutomaticColor = PaletteColor(palette[setting.PaletteSlot - 1]);
        }

        private void ChangeTheme(int theme)
        {
            int previousSize = ActivePalette.Length;
            preferences.Theme = theme;
            foreach (Slot slot in slots) slot.Setting.UseThemeColor = true;
            if (previousSize != ActivePalette.Length) ClearPaletteAssignments();
            ApplyPalette();
            SavePreferences();
            RenderRows(SelectedSlot());
            ApplyLayout();
            streamStatus.Text = "已应用「" + (theme == palettes.Length ? "自定义色卡" : themeNames[theme]) + "」。可点击色块颜色单独调整。";
        }

        private void ClearPaletteAssignments()
        {
            foreach (Slot slot in slots) if (slot.Setting.FollowsTheme) slot.Setting.PaletteSlot = 0;
        }

        private void EditCustomPalette()
        {
            int[] swatches = (int[])palettes[0].Clone();
            if (preferences.CustomPalette != null) Array.Copy(preferences.CustomPalette, swatches, preferences.CustomPalette.Length);
            using (var dialog = new Form { Text = "编辑自定义色卡", Font = Font, StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
                ShowInTaskbar = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(14) }) {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
                var counts = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
                counts.Controls.Add(new Label { Text = "颜色数量（4–8）", AutoSize = true, Margin = new Padding(3, 7, 8, 3) });
                var size = new NumericUpDown { Minimum = 4, Maximum = 8, Width = 90, AccessibleName = "颜色数量",
                    Value = preferences.CustomPalette == null ? 8 : preferences.CustomPalette.Length };
                counts.Controls.Add(size);
                layout.Controls.Add(counts, 0, 0);

                var choices = new TableLayoutPanel { ColumnCount = 4, RowCount = 2, AutoSize = true, Dock = DockStyle.Fill };
                var buttons = new Button[swatches.Length];
                for (int index = 0; index < swatches.Length; index++) {
                    int position = index;
                    var sample = new Button { AutoSize = true, Padding = new Padding(12, 8, 12, 8), UseVisualStyleBackColor = false,
                        FlatStyle = FlatStyle.Flat, AccessibleName = "颜色 " + (index + 1) };
                    Action paint = delegate {
                        sample.Text = "#" + swatches[position].ToString("X6");
                        sample.BackColor = PaletteColor(swatches[position]);
                        sample.ForeColor = LayoutSetting.ReadableForeground(sample.BackColor);
                    };
                    paint();
                    sample.Visible = index < size.Value;
                    sample.Click += delegate {
                        using (var picker = new ColorDialog { FullOpen = true, Color = PaletteColor(swatches[position]) }) {
                            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
                            swatches[position] = picker.Color.ToArgb() & 0xFFFFFF;
                            paint();
                        }
                    };
                    buttons[index] = sample;
                    choices.Controls.Add(sample, index % 4, index / 4);
                }
                size.ValueChanged += delegate {
                    for (int index = 0; index < buttons.Length; index++) buttons[index].Visible = index < size.Value;
                };
                layout.Controls.Add(choices, 0, 1);

                var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
                var cancel = new Button { DialogResult = DialogResult.Cancel };
                var save = new Button { DialogResult = DialogResult.OK };
                StyleButton(cancel, "取消", false);
                StyleButton(save, "保存并应用", true);
                actions.Controls.Add(cancel);
                actions.Controls.Add(save);
                layout.Controls.Add(actions, 0, 2);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (preferences.Theme == palettes.Length && preferences.CustomPalette.Length != (int)size.Value) ClearPaletteAssignments();
                preferences.CustomPalette = swatches.Take((int)size.Value).ToArray();
                ChangeTheme(palettes.Length);
            }
        }

        private void AddPairingControls(TableLayoutPanel page)
        {
            var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true, Margin = Padding.Empty };

            pairingCode.AccessibleName = "安卓 6 位配对码";
            pairingCode.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Enter && pair.Enabled) {
                    e.SuppressKeyPress = true;
                    pair.PerformClick();
                }
            };
            pairingAddress.AccessibleName = "安卓 IP 和端口，可留空";
            fields.Controls.Add(CreatePairingField("安卓配对码", pairingCode));
            fields.Controls.Add(CreatePairingField("IP:端口（选填）", pairingAddress));

            StyleButton(pair, "配对并投屏", true);
            pair.Click += async delegate { await ConnectAndroid(AndroidConnection.WirelessPair); };
            fields.Controls.Add(pair);
            StyleButton(reconnect, "已配对，直接连", false);
            reconnect.Click += async delegate { await ConnectAndroid(AndroidConnection.WirelessReconnect); };
            fields.Controls.Add(reconnect);
            var help = new Button();
            StyleButton(help, "第一次怎么开", false);
            help.Click += delegate { ShowAndroidHelp(); };
            fields.Controls.Add(help);

            androidStatus.Text = "在安卓上打开「无线调试 → 使用配对码配对设备」，保持弹窗打开。";
            androidStatus.AutoSize = true;
            androidStatus.MaximumSize = new Size(680, 0);
            androidStatus.ForeColor = mutedInk;
            androidStatus.Margin = new Padding(0, 0, 0, 12);
            page.Controls.Add(fields, 0, 1);
            page.Controls.Add(androidStatus, 0, 2);
            pairingFields = fields;
        }

        private Control CreatePairingField(string label, TextBox field)
        {
            var group = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false, Margin = new Padding(0, 0, 16, 8) };
            group.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 10, 8, 0) });
            field.Font = inputFont;
            field.Margin = new Padding(0, 4, 0, 0);
            group.Controls.Add(field);
            return group;
        }

        private void ShowAndroidHelp()
        {
            MessageBox.Show(this,
                "USB 有线投屏\r\n" +
                "用数据线连接，打开手机的「USB 调试」并按手机提示确认。然后点电脑上的「USB 投屏」。vivo 通常在「设置 → 系统管理 → 开发者选项」开启 USB 调试。\r\n\r\n" +
                "无线投屏 · 安卓 11 或更新版本\r\n\r\n" +
                "1. 在「设置 → 关于手机」连续点击版本号 7 次。三星通常在「软件信息」里点编译编号，小米通常点 OS 或 MIUI 版本。\r\n" +
                "2. 在设置里搜索「开发者选项」，点「无线调试」并开启。手机和电脑连接同一局域网。\r\n" +
                "3. 点「使用配对码配对设备」，保持弹窗打开，把 6 位码填到电脑。自动发现失败时再填同一弹窗的 IP 和端口。\r\n\r\n" +
                "配对过的手机点「已配对，直接连」。需要手填地址时，用「无线调试」主页的 IP 和端口。\r\n" +
                "支持快捷图块的手机，可在「开发者选项 → 快捷设置开发者图块」添加无线调试开关。",
                "开启安卓无线调试", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void AddStreamControls(TableLayoutPanel page)
        {
            var addressRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 7) };
            addressRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            addressRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            addressRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            addressRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            addressRow.Controls.Add(new Label { Text = "观看地址", AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, 8, 0) }, 0, 0);
            streamUrl.Font = inputFont;
            streamUrl.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            streamUrl.Margin = new Padding(0, 0, 10, 0);
            streamUrl.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                if (quickAddStream.Enabled) quickAddStream.PerformClick();
            };
            addressRow.Controls.Add(streamUrl, 1, 0);
            StyleButton(quickAddStream, "快速新增", true);
            quickAddStream.Margin = Padding.Empty;
            quickAddStream.Click += async delegate { await OpenStreamBrowser(true); };
            addressRow.Controls.Add(quickAddStream, 2, 0);
            page.Controls.Add(addressRow, 0, 3);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true, Margin = Padding.Empty };
            StyleButton(installStream, "USB 快速安装 ScreenStream", false);
            installStream.AccessibleName = "通过 USB 安装开源手机投屏软件 ScreenStream";
            installStream.Click += async delegate { await InstallStreamOnPhone(); };
            actions.Controls.Add(installStream);
            var apk = new Button();
            StyleButton(apk, "打开 APK 位置", false);
            apk.Click += delegate {
                if (!File.Exists(ScreenStreamApkPath)) {
                    streamStatus.Text = "安装目录中缺少 ScreenStream APK，请重新运行电脑安装包。";
                    return;
                }
                using (Process.Start("explorer.exe", "/select,\"" + ScreenStreamApkPath + "\"")) { }
                streamStatus.Text = "将 APK 发到安卓手机安装，打开 ScreenStream 并开始局域网共享。";
            };
            actions.Controls.Add(apk);
            StyleButton(identifyStream, "识别地址", false);
            identifyStream.Click += async delegate { await IdentifyStreamAddress(); };
            actions.Controls.Add(identifyStream);
            StyleButton(openStream, "打开浏览器", false);
            openStream.Click += async delegate { await OpenStreamBrowser(false); };
            actions.Controls.Add(openStream);
            StyleButton(addStream, "添加观看窗口", false);
            addStream.Click += delegate { AddStreamWindow(); };
            actions.Controls.Add(addStream);
            streamStatus.AutoSize = true;
            streamStatus.MaximumSize = new Size(680, 0);
            streamStatus.ForeColor = mutedInk;
            streamStatus.Margin = new Padding(0, 0, 0, 8);
            streamStatus.Text = "手机和电脑连同一 Wi-Fi。手机开始局域网共享后，填观看地址并按回车。";
            page.Controls.Add(actions, 0, 4);
            page.Controls.Add(streamStatus, 0, 5);
        }

        private static string ScreenStreamApkPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "安装包", "ScreenStream-4.5.2.apk"); }
        }

        private AndroidPairing OpenUsbConnector()
        {
            string adb = AndroidPairing.FindAdb();
            if (adb != null) return new AndroidPairing(null, adb);
            string scrcpy = SelectScrcpy();
            return scrcpy == null ? null : new AndroidPairing(scrcpy);
        }

        private async Task InstallStreamOnPhone()
        {
            string apkPath = ScreenStreamApkPath;
            if (!File.Exists(apkPath)) {
                streamStatus.Text = "请将 ScreenStream-4.5.2.apk 放到工具旁的「安装包」文件夹。";
                return;
            }
            installStream.Enabled = identifyStream.Enabled = false;
            streamStatus.Text = "正在识别 USB 手机…";
            try {
                var connector = OpenUsbConnector();
                if (connector == null) {
                    streamStatus.Text = "未找到 ADB。可以重新安装电脑程序，或打开 APK 位置手动安装。";
                    return;
                }
                var phones = await Task.Run(() => connector.FindUsbDevices());
                if (IsDisposed || Disposing) return;
                if (phones.Length == 0) throw new InvalidOperationException("请用数据线连接安卓手机，开启 USB 调试后再点此按钮。");
                var phone = phones.Length == 1 ? phones[0] :
                    PickItems("选择要安装 ScreenStream 的手机", "安装", phones, SelectionMode.One).FirstOrDefault();
                if (phone == null) { streamStatus.Text = "点「USB 快速安装 ScreenStream」可重新选择手机。"; return; }
                if (phone.State != "device") throw new InvalidOperationException("请在手机上确认 USB 调试，连接就绪后再试。");
                streamStatus.Text = "正在安装，请留意手机上的确认提示…";
                await Task.Run(() => connector.InstallScreenStream(phone.Serial, apkPath));
                if (IsDisposed || Disposing) return;
                streamStatus.Text = "安装已验证。请在手机上开始局域网共享。";
                try {
                    var ip = await Task.Run(() => connector.ReadWifiAddress(phone.Serial));
                    if (!IsDisposed && !Disposing) SetDetectedAddress(ip);
                } catch (InvalidOperationException) { }
                catch (IOException) { }
                catch (TimeoutException) { }
            } catch (InvalidOperationException ex) {
                if (!IsDisposed) streamStatus.Text = ex.Message;
            } catch (TimeoutException ex) {
                if (!IsDisposed) streamStatus.Text = ex.Message;
            } catch (Win32Exception) {
                if (!IsDisposed) streamStatus.Text = "无法启动 ADB，请重新安装电脑程序或改用「打开 APK 位置」。";
            } catch (IOException) {
                if (!IsDisposed) streamStatus.Text = "无法读取安装包或 USB 连接中断，请检查后重试。";
            } catch (UnauthorizedAccessException) {
                if (!IsDisposed) streamStatus.Text = "当前用户无法读取 ScreenStream 安装包。";
            } finally {
                if (!IsDisposed) installStream.Enabled = identifyStream.Enabled = true;
            }
        }

        private async Task<bool> IdentifyStreamAddress()
        {
            if (!identifyStream.Enabled) return false;
            installStream.Enabled = identifyStream.Enabled = openStream.Enabled = false;
            streamStatus.Text = "正在识别 USB 手机的 Wi-Fi 地址…";
            try {
                var connector = OpenUsbConnector();
                if (connector == null) {
                    streamStatus.Text = "未找到 ADB。请填写手机 ScreenStream 显示的观看地址。";
                    return false;
                }
                var phones = await Task.Run(() => connector.FindUsbDevices());
                if (IsDisposed || Disposing) return false;
                if (phones.Length == 0) throw new InvalidOperationException("接上 USB 手机可识别地址。已用过的地址可以直接从列表选择。");
                var phone = phones.Length == 1 ? phones[0] :
                    PickItems("选择要识别的手机", "识别地址", phones, SelectionMode.One).FirstOrDefault();
                if (phone == null) { streamStatus.Text = "请选择一台要观看的手机。"; return false; }
                var ip = await Task.Run(() => connector.ReadWifiAddress(phone.Serial));
                if (IsDisposed || Disposing) return false;
                SetDetectedAddress(ip);
                return true;
            } catch (InvalidOperationException ex) {
                if (!IsDisposed) streamStatus.Text = ex.Message;
            } catch (TimeoutException ex) {
                if (!IsDisposed) streamStatus.Text = ex.Message;
            } catch (Win32Exception) {
                if (!IsDisposed) streamStatus.Text = "无法启动 ADB，请填写手机 ScreenStream 显示的观看地址。";
            } catch (IOException) {
                if (!IsDisposed) streamStatus.Text = "USB 连接中断，请重新连接后再试。";
            } finally {
                if (!IsDisposed) installStream.Enabled = identifyStream.Enabled = openStream.Enabled = true;
            }
            return false;
        }

        private void SetDetectedAddress(System.Net.IPAddress ip)
        {
            var address = streamAddresses.FirstOrDefault(item => item.Host == ip.ToString()) ??
                new UriBuilder("http", ip.ToString(), ScreenStreamPort).Uri;
            RememberStreamAddress(address);
            streamStatus.Text = "已填入观看地址。请先在手机上开始共享，端口改过时可以直接编辑地址。";
        }

        internal static bool TryStreamAddress(string text, out Uri address)
        {
            address = null;
            return !string.IsNullOrWhiteSpace(text)
                && Uri.TryCreate(text.Contains("://") ? text : "http://" + text, UriKind.Absolute, out address)
                && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
                && !string.IsNullOrEmpty(address.Host) && string.IsNullOrEmpty(address.UserInfo);
        }

        private string StreamHistoryPath()
        {
            return Path.Combine(Path.GetDirectoryName(layoutPath), "stream-addresses.txt");
        }

        private void LoadStreamAddresses()
        {
            try {
                if (!File.Exists(StreamHistoryPath())) return;
                foreach (string line in File.ReadLines(StreamHistoryPath()).Take(20)) {
                    Uri address;
                    if (TryStreamAddress(line.Trim(), out address) && !streamAddresses.Contains(address)) streamAddresses.Add(address);
                }
                streamUrl.Items.AddRange(streamAddresses.Select(address => (object)address.AbsoluteUri).ToArray());
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void RememberStreamAddress(Uri address)
        {
            streamAddresses.Remove(address);
            streamAddresses.Insert(0, address);
            if (streamAddresses.Count > 20) streamAddresses.RemoveAt(streamAddresses.Count - 1);
            string[] lines = streamAddresses.Select(item => item.AbsoluteUri).ToArray();
            streamUrl.Items.Clear();
            streamUrl.Items.AddRange(lines);
            streamUrl.Text = address.AbsoluteUri;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(layoutPath));
                File.WriteAllLines(StreamHistoryPath(), lines);
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool IsViewingBrowser(WindowSource window)
        {
            return new[] { "msedge", "chrome", "firefox", "brave", "opera" }
                .Contains(window.ProcessName, StringComparer.OrdinalIgnoreCase);
        }

        internal static bool TryResolveStreamAddress(string text, IEnumerable<Uri> history, out Uri address, out string error)
        {
            text = text.Trim();
            error = null;
            if (text.Length > 0 && text.All(ch => ch >= '0' && ch <= '9')) {
                address = null;
                int octet;
                if (text.Length > 3 || !int.TryParse(text, out octet) || octet > 255) {
                    error = "IP 末位请输入 0 到 255。";
                    return false;
                }
                var basis = history.FirstOrDefault(item => item.HostNameType == UriHostNameType.IPv4);
                if (basis == null) {
                    error = "先填一次完整 IPv4 观看地址，之后就可以只填末位。";
                    return false;
                }
                string host = basis.Host.Substring(0, basis.Host.LastIndexOf('.') + 1)
                    + octet.ToString(System.Globalization.CultureInfo.InvariantCulture);
                address = new UriBuilder(basis.Scheme, host, basis.Port).Uri;
                return true;
            }
            if (TryStreamAddress(text, out address)) return true;
            error = "请填写 IP 末位，或手机 ScreenStream 显示的完整观看地址。";
            return false;
        }

        private async Task OpenStreamBrowser(bool addAfterOpen)
        {
            if (!openStream.Enabled) return;
            if (streamUrl.Text.Trim().Length == 0) {
                streamStatus.Text = "请先在手机上开始局域网共享，再填 ScreenStream 显示的观看地址。";
                streamUrl.Focus();
                return;
            }
            Uri address;
            string error;
            if (!TryResolveStreamAddress(streamUrl.Text, streamAddresses, out address, out error)) {
                streamStatus.Text = error;
                streamUrl.Focus();
                return;
            }

            openStream.Enabled = addStream.Enabled = quickAddStream.Enabled = false;
            lastStreamWindow = IntPtr.Zero;
            lastOpenedStreamAddress = address;
            var previous = new HashSet<IntPtr>(WindowSources.Find().Select(item => item.Handle));
            try {
                Slot saved = FindViewingSlot(address);
                if (addAfterOpen && saved != null && saved.Window != null && previous.Contains(saved.Window.Handle)) {
                    RememberStreamAddress(address);
                    AddViewingWindow(saved.Window, address);
                    return;
                }
                string x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string browser = new[] {
                    Path.Combine(x86, "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(x86, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
                }.FirstOrDefault(File.Exists);
                if (browser == null) {
                    if (addAfterOpen) AddStreamAddress(address);
                    else streamStatus.Text = "单独打开观看页需要 Edge 或 Chrome。也可以点「快速新增」直接在演示中播放。";
                    return;
                }
                // A separate profile keeps these switches from being ignored by the regular browser process.
                string profile = Path.Combine(Path.GetDirectoryName(layoutPath), "LiveViewer");
                Directory.CreateDirectory(profile);
                string browserName = Path.GetFileNameWithoutExtension(browser);
                Size initialSize = WindowSources.ViewerLaunchSize(Handle);
                string args = "--user-data-dir=\"" + profile + "\" --no-first-run --no-default-browser-check"
                    + " --disable-features=CalculateNativeWinOcclusion,ApplyNativeOcclusionToCompositor,IntensiveWakeUpThrottling"
                    + " --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-background-timer-throttling"
                    + " --window-size=" + initialSize.Width + "," + initialSize.Height
                    + " --app=\"" + address.AbsoluteUri.Replace("\"", "%22") + "\"";
                using (Process.Start(new ProcessStartInfo(browser, args) { UseShellExecute = false })) { }
                RememberStreamAddress(address);
                WindowSource opened = null;
                for (int i = 0; i < 24; i++) {
                    await Task.Delay(200);
                    if (IsDisposed || Disposing) return;
                    var added = WindowSources.Find().Where(item =>
                        item.ProcessName.Equals(browserName, StringComparison.OrdinalIgnoreCase) && !previous.Contains(item.Handle)).ToArray();
                    if (added.Length == 1) { opened = added[0]; lastStreamWindow = opened.Handle; break; }
                    if (added.Length > 1) break;
                }
                if (addAfterOpen && opened != null) AddViewingWindow(opened, address);
                else if (opened != null) {
                    FitViewingWindow(opened, address);
                    if (saved != null && slots.Contains(saved)) {
                        BindViewingWindow(saved, opened, address);
                        RenderRows(SelectedSlot());
                        ApplyLayout();
                        streamStatus.Text = "观看窗口已关联到「" + saved.Setting.Role + "」。";
                    } else streamStatus.Text = "观看窗口已打开，点「添加观看窗口」加入演示。";
                } else if (addAfterOpen) AddStreamAddress(address);
                else streamStatus.Text = "已打开地址。点「添加观看窗口」选择对应的浏览器窗口。";
            } catch (Win32Exception) {
                if (addAfterOpen) AddStreamAddress(address);
                else streamStatus.Text = "浏览器启动失败，请检查 Edge 或 Chrome 是否可用。";
            } catch (IOException) {
                streamStatus.Text = "无法建立专用观看窗口的本地配置，请检查存储权限。";
            } catch (UnauthorizedAccessException) {
                streamStatus.Text = "无法建立专用观看窗口的本地配置，请检查存储权限。";
            } finally {
                if (!IsDisposed) {
                    openStream.Enabled = addStream.Enabled = quickAddStream.Enabled = true;
                    if (addAfterOpen) { Activate(); streamUrl.Focus(); streamUrl.SelectAll(); }
                }
            }
        }

        private void AddStreamAddress(Uri address)
        {
            var slot = FindViewingSlot(address);
            if (slot == null) {
                var setting = new LayoutSetting { Key = "screenstream:" + address.AbsoluteUri,
                    StreamAddress = address.AbsoluteUri, Title = address.Authority, Role = address.Authority };
                AssignPaletteColor(setting);
                slot = new Slot { Setting = setting };
                slots.Add(slot);
            }
            slot.Setting.Included = true;
            RememberStreamAddress(address);
            RenderRows(slot);
            ApplyLayout();
            streamStatus.Text = "观看地址已加入，点「打开演示窗口」即可直连。";
        }

        private void AddStreamWindow()
        {
            var browsers = WindowSources.Find().Where(IsViewingBrowser).ToArray();
            if (browsers.Length == 0) { streamStatus.Text = "请先打开 ScreenStream 观看页。"; return; }
            var window = browsers.FirstOrDefault(item => item.Handle == lastStreamWindow) ??
                PickItems("选择 ScreenStream 观看窗口", "添加窗口", browsers, SelectionMode.One).FirstOrDefault();
            if (window == null) { streamStatus.Text = "请先打开观看页，再选择浏览器窗口。"; return; }
            AddViewingWindow(window, window.Handle == lastStreamWindow ? lastOpenedStreamAddress : null);
        }

        private void AddViewingWindow(WindowSource window, Uri address)
        {
            var slot = FindViewingSlot(address)
                ?? slots.FirstOrDefault(item => item.Window != null && item.Window.Handle == window.Handle)
                ?? slots.FirstOrDefault(item => item.Window == null && item.Setting.Key == window.Key);
            if (slot == null) {
                AddSource(window);
                slot = slots.Last();
                if (slot.Setting.Role == window.Title)
                    slot.Setting.Role = address == null ? "ScreenStream" : address.Authority;
            } else {
                slot.Setting.Included = true;
            }
            BindViewingWindow(slot, window, address);
            Uri viewingAddress;
            if (slot.TryGetStreamAddress(out viewingAddress)) FitViewingWindow(window, viewingAddress);
            RenderRows(slot);
            ApplyLayout();
            streamStatus.Text = address == null ? "观看窗口已加入演示，可修改角色标签和顺序。"
                : "观看窗口已加入演示。ScreenStream 局域网直播可在浏览器最小化后继续展示。";
        }

        private Slot FindViewingSlot(Uri address)
        {
            if (address == null) return null;
            return slots.FirstOrDefault(item => {
                Uri saved;
                return item.TryGetStreamAddress(out saved) && saved == address;
            });
        }

        private void BindViewingWindow(Slot slot, WindowSource window, Uri address)
        {
            foreach (Slot item in slots.Where(item => item != slot && item.Window != null && item.Window.Handle == window.Handle))
                item.Window = null;
            slot.Window = window;
            slot.Setting.Key = window.Key;
            slot.Setting.Title = window.Title;
            if (address != null) slot.Setting.StreamAddress = address.AbsoluteUri;
        }

        private async void FitViewingWindow(WindowSource window, Uri address)
        {
            if (window.Minimized || !sizingViewers.Add(window.Handle)) return;
            try {
                Size frame = await ScreenStreamFeed.ReadFrameSizeAsync(address);
                if (!IsDisposed && !Disposing && !frame.IsEmpty) WindowSources.FitViewingWindow(window, frame);
            } finally {
                sizingViewers.Remove(window.Handle);
            }
        }

        private async Task ConnectAndroid(AndroidConnection connection)
        {
            bool usePairingCode = connection == AndroidConnection.WirelessPair;
            string pin = pairingCode.Text.Trim();
            string address = pairingAddress.Text.Trim();
            if (usePairingCode && (pin.Length != 6 || pin.Any(ch => ch < '0' || ch > '9'))) {
                androidStatus.Text = "请输入手机弹窗里的 6 位配对码。";
                pairingCode.Focus();
                return;
            }

            string scrcpy = SelectScrcpy();
            if (scrcpy == null) return;
            openUsb.Enabled = pair.Enabled = reconnect.Enabled = pairingCode.Enabled = pairingAddress.Enabled = false;
            androidStatus.Text = connection == AndroidConnection.Usb ? "正在查找 USB 手机…" :
                usePairingCode ? "正在寻找并配对手机…" : "正在连接已配对的手机…";

            try {
                var connector = new AndroidPairing(scrcpy);
                string device;
                if (connection == AndroidConnection.Usb) {
                    var phones = await Task.Run(() => connector.FindUsbDevices());
                    if (IsDisposed || Disposing) return;
                    if (phones.Length == 0)
                        throw new InvalidOperationException("电脑还没识别到 USB 安卓。请解锁手机，开启 USB 调试，并确认使用的是数据线。");
                    var phone = phones.Length == 1 ? phones[0] :
                        PickItems("选择 USB 安卓手机", "开始投屏", phones, SelectionMode.One).FirstOrDefault();
                    if (phone == null) {
                        androidStatus.Text = "点「USB 投屏」可以再次选择手机。";
                        return;
                    }
                    if (phone.State == "unauthorized")
                        throw new InvalidOperationException("请在手机上确认「允许 USB 调试」，然后再点「USB 投屏」。");
                    if (phone.State != "device")
                        throw new InvalidOperationException("手机 USB 连接还没就绪。请解锁手机，重新插拔数据线后重试。");
                    device = phone.Serial;
                } else {
                    device = await Task.Run(() => usePairingCode ? connector.Pair(pin, address) : connector.ConnectPaired(address));
                }
                if (IsDisposed || Disposing) return;
                Process current;
                if (!androidWindows.TryGetValue(device, out current) || current.HasExited) {
                    if (current != null) current.Dispose();
                    string title = NextAndroidTitle();
                    androidStatus.Text = "已连接，正在打开安卓画面…";
                    androidWindows[device] = await Task.Run(() => connector.OpenWindow(device, title));
                }
                if (IsDisposed || Disposing) return;
                if (connection != AndroidConnection.Usb) {
                    pairingCode.Clear();
                    pairingAddress.Clear();
                }
                RefreshSources(true);
                androidStatus.Text = connection == AndroidConnection.Usb
                    ? "USB 安卓已连接，画面会自动加入列表。" : "安卓已连接，投屏窗口打开后会自动加入列表。";
            } catch (InvalidOperationException ex) {
                if (!IsDisposed) androidStatus.Text = ex.Message;
            } catch (TimeoutException ex) {
                if (!IsDisposed) androidStatus.Text = ex.Message;
            } catch (Win32Exception) {
                if (!IsDisposed) androidStatus.Text = "安卓投屏程序启动失败，请重新选择 scrcpy.exe 后再试。";
            } catch (IOException) {
                if (!IsDisposed) androidStatus.Text = connection == AndroidConnection.Usb
                    ? "USB 连接中断。请检查数据线，然后再点「USB 投屏」。" : "安卓连接中断。请保持手机弹窗打开，再试一次。";
            } finally {
                if (!IsDisposed) openUsb.Enabled = pair.Enabled = reconnect.Enabled = pairingCode.Enabled = pairingAddress.Enabled = true;
            }
        }

        private string NextAndroidTitle()
        {
            var names = new HashSet<string>(WindowSources.Find().Select(window => window.Title)
                .Concat(slots.Select(slot => slot.Setting.Title)), StringComparer.OrdinalIgnoreCase);
            int next = 1;
            while (names.Contains("Android-" + next)) next++;
            return "Android-" + next;
        }

        private string SelectScrcpy()
        {
            string settingPath = Path.Combine(Path.GetDirectoryName(layoutPath), "scrcpy-path.txt");
            string remembered = null;
            try { if (File.Exists(settingPath)) remembered = File.ReadAllText(settingPath).Trim(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            string ready = AndroidPairing.FindScrcpy(remembered);
            if (ready != null) return ready;
            using (var picker = new OpenFileDialog {
                Title = "选择官方 scrcpy 解压目录中的 scrcpy.exe", Filter = "scrcpy.exe|scrcpy.exe", CheckFileExists = true,
            }) {
                if (picker.ShowDialog(this) != DialogResult.OK) return null;
                try {
                    Directory.CreateDirectory(Path.GetDirectoryName(settingPath));
                    File.WriteAllText(settingPath, picker.FileName);
                } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return picker.FileName;
            }
        }

        private void StyleButton(Button button, string text, bool accent)
        {
            button.Text = text;
            button.AutoSize = true;
            button.Padding = new Padding(10, 3, 10, 3);
            button.MinimumSize = new Size(66, 37);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = accent ? primary : Color.FromArgb(209, 218, 230);
            button.BackColor = accent ? primary : Color.White;
            button.ForeColor = accent ? Color.White : ink;
            button.Margin = new Padding(0, 0, 8, 9);
        }

        private void SetUpGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.BackgroundColor = Color.White;
            grid.GridColor = Color.FromArgb(227, 234, 242);
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(233, 240, 249);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = ink;
            grid.DefaultCellStyle.ForeColor = ink;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(222, 239, 248);
            grid.DefaultCellStyle.SelectionForeColor = ink;
            grid.ColumnHeadersHeight = Math.Max(36, grid.Font.Height + 10);
            grid.RowTemplate.Height = Math.Max(40, grid.Font.Height + 12);
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.MultiSelect = true;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Share", HeaderText = "显示", Width = ColumnWidth("显示") });
            AddColumn("Order", "顺序", ColumnWidth("顺序"), true);
            var role = AddColumn("Role", "角色标签", ColumnWidth("角色标签名"), false);
            role.MinimumWidth = role.Width;
            role.FillWeight = 26;
            role.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            var title = AddColumn("Title", "画面窗口", ColumnWidth("画面窗口名称"), true);
            title.MinimumWidth = title.Width;
            title.FillWeight = 74;
            title.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            var state = AddColumn("State", "状态", ColumnWidth("窗口已最小化") + 14, true);
            state.MinimumWidth = state.Width;
            grid.CurrentCellDirtyStateChanged += delegate {
                if (grid.CurrentCell is DataGridViewCheckBoxCell && grid.IsCurrentCellDirty)
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.CellValueChanged += OnCellChanged;
            grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e) {
                if (e.RowIndex >= 0 && e.ColumnIndex == grid.Columns["Role"].Index) {
                    grid.CurrentCell = grid.Rows[e.RowIndex].Cells["Role"];
                    grid.BeginEdit(true);
                }
            };
            grid.SelectionChanged += delegate { UpdateButtons(); };
        }

        private int ColumnWidth(string sample)
        {
            return TextRenderer.MeasureText(sample, grid.Font).Width + grid.Font.Height;
        }

        private DataGridViewColumn AddColumn(string key, string label, int width, bool readOnly)
        {
            var column = new DataGridViewTextBoxColumn {
                Name = key, HeaderText = label, Width = width, ReadOnly = readOnly,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            grid.Columns.Add(column);
            return column;
        }

        private void RefreshSources(bool force)
        {
            List<WindowSource> windows = WindowSources.Find();
            var lookup = windows.ToDictionary(window => window.Key, StringComparer.OrdinalIgnoreCase);
            var byHandle = windows.ToDictionary(window => window.Handle);
            var assigned = new HashSet<IntPtr>();
            bool changed = false;
            foreach (Slot slot in slots) {
                WindowSource previous = slot.Window;
                WindowSource current;
                if (slot.Window == null || !byHandle.TryGetValue(slot.Window.Handle, out current)
                    || slot.Window.ProcessId != current.ProcessId) lookup.TryGetValue(slot.Setting.Key, out current);
                if (current != null && !assigned.Add(current.Handle)) current = null;
                if (slot.Window == null ? current != null : current == null || slot.Window.Handle != current.Handle
                    || slot.Window.Title != current.Title || slot.Window.Minimized != current.Minimized) changed = true;
                slot.Window = current;
                if (current != null) {
                    slot.Setting.Key = current.Key;
                    slot.Setting.Title = current.Title;
                    Uri address;
                    if ((previous == null || previous.Handle != current.Handle || previous.Minimized)
                        && !current.Minimized && IsViewingBrowser(current) && slot.TryGetStreamAddress(out address))
                        FitViewingWindow(current, address);
                }
            }

            foreach (WindowSource window in windows.Where(item => item.PhoneKind.Length != 0
                && !removedSlots.ContainsKey(item.Key) && assigned.Add(item.Handle))) {
                AddSource(window);
                changed = true;
            }
            if (changed || force) RenderRows(SelectedSlot());
            if (changed && stage != null) stage.UpdateSources(slots, preferences.TagFontSize);
            RefreshStreamChecks(force);
        }

        private void RefreshStreamChecks(bool force)
        {
            var addresses = new HashSet<Uri>();
            foreach (Slot slot in slots) {
                Uri address;
                if (slot.TryGetStreamAddress(out address)) addresses.Add(address);
            }
            foreach (Uri address in streamChecks.Keys.Where(address => !addresses.Contains(address)).ToArray())
                streamChecks.Remove(address);

            foreach (Uri address in addresses) {
                StreamCheck check;
                if (!streamChecks.TryGetValue(address, out check)) {
                    check = new StreamCheck();
                    streamChecks.Add(address, check);
                }
                if (stage != null && stage.IsReceivingStream(address)) continue;
                if (!check.Checking && (force || DateTime.UtcNow >= check.NextCheck)) CheckStream(address, check);
            }
            UpdateStatusCells();
        }

        private async void CheckStream(Uri address, StreamCheck check)
        {
            check.Checking = true;
            Size frame = await ScreenStreamFeed.ReadFrameSizeAsync(address);
            check.HasFrame = !frame.IsEmpty;
            check.NextCheck = DateTime.UtcNow.AddSeconds(5);
            check.Checking = false;
            if (!IsDisposed && !Disposing) UpdateStatusCells();
        }

        private string SourceStatus(Slot slot)
        {
            Uri address;
            if (slot.TryGetStreamAddress(out address)) {
                if (stage != null && stage.IsReceivingStream(address)) return "直连播放中";
                StreamCheck check;
                if (streamChecks.TryGetValue(address, out check)) {
                    if (check.HasFrame) return "画面已连接";
                    if (check.NextCheck == DateTime.MinValue) return "检查画面中";
                }
                return slot.Window == null || slot.Window.Minimized ? "等待画面" : "窗口已打开";
            }
            if (slot.Window == null) return "等待窗口";
            return slot.Window.Minimized ? "窗口已最小化" : "窗口已就绪";
        }

        private void UpdateStatusCells()
        {
            foreach (DataGridViewRow row in grid.Rows) {
                var slot = row.Tag as Slot;
                if (slot == null) continue;
                string statusText = SourceStatus(slot);
                if (!Equals(row.Cells["State"].Value, statusText)) row.Cells["State"].Value = statusText;
            }
        }

        private void AddSource(WindowSource window)
        {
            LayoutSetting saved;
            if (removedSlots.TryGetValue(window.Key, out saved)) {
                removedSlots.Remove(window.Key);
                saved.Removed = false;
                saved.Included = true;
                AssignPaletteColor(saved);
                slots.Add(new Slot { Window = window, Setting = saved });
                return;
            }
            int count = slots.Count(item => item.Setting.Kind == window.PhoneKind) + 1;
            string role = window.Title;
            if (window.PhoneKind == "安卓") role = "安卓 " + count;
            if (window.PhoneKind == "iPhone") role = count == 1 ? "iPhone" : "iPhone " + count;
            var setting = new LayoutSetting {
                Key = window.Key, Title = window.Title, Kind = window.PhoneKind, Role = role, Included = true,
            };
            AssignPaletteColor(setting);
            slots.Add(new Slot { Window = window, Setting = setting });
        }

        private void RenderRows(Slot selected)
        {
            var previous = selected == SelectedSlot() ? new HashSet<Slot>(SelectedSlots()) : new HashSet<Slot>();
            populating = true;
            grid.Rows.Clear();
            for (int i = 0; i < slots.Count; i++) {
                Slot slot = slots[i];
                int row = grid.Rows.Add(slot.Setting.Included, i + 1, slot.Setting.Role, slot.Setting.Title, SourceStatus(slot));
                grid.Rows[row].Tag = slot;
                var role = grid.Rows[row].Cells["Role"];
                role.Style.BackColor = role.Style.SelectionBackColor = slot.Setting.TagBackground;
                role.Style.ForeColor = role.Style.SelectionForeColor = slot.Setting.TagForeground;
                if (slot == selected) grid.CurrentCell = grid.Rows[row].Cells["Role"];
            }
            if (previous.Count > 1) {
                foreach (DataGridViewRow row in grid.Rows) row.Selected = previous.Contains((Slot)row.Tag);
            }
            populating = false;
            UpdateButtons();
        }

        private Slot SelectedSlot()
        {
            return grid.CurrentRow == null ? null : grid.CurrentRow.Tag as Slot;
        }

        private Slot[] SelectedSlots()
        {
            return grid.SelectedRows.Cast<DataGridViewRow>().Select(row => row.Tag as Slot).Where(slot => slot != null).ToArray();
        }

        private void RemoveSelected()
        {
            grid.EndEdit();
            var selected = new HashSet<Slot>(SelectedSlots());
            int next = slots.FindIndex(selected.Contains);
            if (next < 0) return;
            foreach (Slot slot in selected) {
                slot.Setting.Removed = true;
                removedSlots[slot.Setting.Key] = slot.Setting;
            }
            slots.RemoveAll(selected.Contains);
            RenderRows(slots.Count == 0 ? null : slots[Math.Min(next, slots.Count - 1)]);
            ApplyLayout();
        }

        private void OnCellChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (populating || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var row = grid.Rows[e.RowIndex];
            var slot = row.Tag as Slot;
            if (slot == null) return;
            string column = grid.Columns[e.ColumnIndex].Name;
            if (column != "Share" && column != "Role") return;
            if (column == "Share") slot.Setting.Included = Convert.ToBoolean(row.Cells["Share"].Value);
            if (column == "Role") {
                string role = Convert.ToString(row.Cells["Role"].Value).Trim();
                slot.Setting.Role = role.Length == 0 ? slot.Setting.Title : role;
                if (role.Length == 0) {
                    populating = true;
                    row.Cells["Role"].Value = slot.Setting.Role;
                    populating = false;
                }
            }
            ApplyLayout();
        }

        private void MoveSelected(int offset)
        {
            grid.EndEdit();
            Slot selected = SelectedSlot();
            int index = slots.IndexOf(selected);
            int destination = index + offset;
            if (index < 0 || destination < 0 || destination >= slots.Count) return;
            slots.RemoveAt(index);
            slots.Insert(destination, selected);
            RenderRows(selected);
            ApplyLayout();
        }

        private void PickTagColor()
        {
            Slot selected = SelectedSlot();
            if (selected == null) return;
            using (var picker = new ColorDialog { Color = selected.Setting.TagBackground, AnyColor = true,
                CustomColors = ActivePalette.Select(rgb => ColorTranslator.ToWin32(PaletteColor(rgb))).ToArray() }) {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                selected.Setting.TagColorArgb = picker.Color.ToArgb();
                selected.Setting.UseThemeColor = false;
            }
            RenderRows(selected);
            ApplyLayout();
        }

        private void PickWindows()
        {
            var keys = new HashSet<string>(slots.Select(item => item.Setting.Key), StringComparer.OrdinalIgnoreCase);
            var available = WindowSources.Find().Where(window => !keys.Contains(window.Key)).ToArray();
            var selected = PickItems("选择其他窗口", "添加所选窗口", available, SelectionMode.MultiExtended);
            if (selected.Length == 0) return;
            foreach (WindowSource window in selected) AddSource(window);
            RenderRows(slots.LastOrDefault());
            ApplyLayout();
        }

        private T[] PickItems<T>(string title, string acceptText, T[] available, SelectionMode selection)
        {
            using (var picker = new Form { Text = title, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(570, 315), MinimizeBox = false, MaximizeBox = false, Font = Font }) {
                var list = new ListBox { Dock = DockStyle.Fill, SelectionMode = selection };
                list.Items.AddRange(available.Cast<object>().ToArray());
                var add = new Button { Text = acceptText, Dock = DockStyle.Bottom, Height = 38, DialogResult = DialogResult.OK, Enabled = false };
                list.SelectedIndexChanged += delegate { add.Enabled = list.SelectedItems.Count > 0; };
                picker.Controls.Add(list);
                picker.Controls.Add(add);
                picker.AcceptButton = add;
                return picker.ShowDialog(this) == DialogResult.OK ? list.SelectedItems.Cast<T>().ToArray() : new T[0];
            }
        }

        private void OpenStage()
        {
            grid.EndEdit();
            if (stage == null || stage.IsDisposed) {
                stage = new StageForm();
                stage.FormClosed += delegate { stage = null; UpdateButtons(); };
                stage.UpdateSources(slots, preferences.TagFontSize);
                stage.Show();
            } else {
                if (stage.WindowState == FormWindowState.Minimized) stage.WindowState = FormWindowState.Normal;
                stage.Activate();
            }
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            if (populating) return;
            Slot current = SelectedSlot();
            int selected = slots.IndexOf(current);
            int selectedCount = SelectedSlots().Length;
            moveUp.Enabled = selectedCount == 1 && selected > 0;
            moveDown.Enabled = selectedCount == 1 && selected >= 0 && selected + 1 < slots.Count;
            remove.Enabled = selectedCount > 0;
            tagColor.Enabled = current != null;
            tagColor.BackColor = current == null ? Color.White : current.Setting.TagBackground;
            tagColor.ForeColor = current == null ? ink : current.Setting.TagForeground;
            int included = slots.Count(item => item.Setting.Included);
            launch.Enabled = included > 0 || stage != null;
            launch.Text = stage == null ? "打开演示窗口" : "显示演示窗口";
            status.Text = slots.Count == 0
                ? "输入手机 ScreenStream 的观看地址，点「快速新增」。"
                : "已勾选 " + included + " 路  ·  双击角色标签修改  ·  演示窗口按 F11 全屏";
            if (!layoutSaved) status.Text = "布局保存失败，当前演示仍然可用。";
        }

        private void ApplyLayout()
        {
            SaveLayout();
            if (stage != null) stage.UpdateSources(slots, preferences.TagFontSize);
            RefreshStreamChecks(false);
            UpdateButtons();
        }

        private void LoadLayout()
        {
            var directory = Path.GetDirectoryName(layoutPath);
            var existing = new[] { layoutPath, Path.Combine(directory, "layout-v2.xml"), Path.Combine(directory, "layout.xml") }
                .FirstOrDefault(File.Exists);
            if (existing == null) return;
            try {
                using (var stream = File.OpenRead(existing)) {
                    var settings = (List<LayoutSetting>)serializer.Deserialize(stream);
                    var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (LayoutSetting item in settings.Where(item => item != null && !string.IsNullOrEmpty(item.Key) && keys.Add(item.Key))) {
                        if (item.Removed) removedSlots[item.Key] = item;
                        else slots.Add(new Slot { Setting = item });
                    }
                }
            } catch (InvalidOperationException) {
                // A damaged layout can be recreated by opening the projection windows.
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private string PreferencesPath
        {
            get { return Path.Combine(Path.GetDirectoryName(layoutPath), "preferences.xml"); }
        }

        private void LoadPreferences()
        {
            if (!File.Exists(PreferencesPath)) {
                var previous = slots.FirstOrDefault(slot => slot.Setting.Included && slot.Setting.TagFontSize != 0);
                if (previous != null) preferences.TagFontSize = previous.Setting.DisplayFontSize;
                return;
            }
            try {
                using (var stream = File.OpenRead(PreferencesPath)) {
                    var saved = (AppSettings)settingsSerializer.Deserialize(stream);
                    if (saved != null) preferences = saved;
                }
            } catch (InvalidOperationException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (preferences.TagFontSize < LayoutSetting.MinTagFontSize || preferences.TagFontSize > LayoutSetting.MaxTagFontSize)
                preferences.TagFontSize = LayoutSetting.DefaultTagFontSize;
            if (preferences.CustomPalette != null && (preferences.CustomPalette.Length < 4 || preferences.CustomPalette.Length > 8))
                preferences.CustomPalette = null;
            if (preferences.Theme < 0 || preferences.Theme > palettes.Length || (preferences.Theme == palettes.Length && preferences.CustomPalette == null))
                preferences.Theme = 0;
        }

        private void SavePreferences()
        {
            if (!SaveXml(PreferencesPath, settingsSerializer, preferences)) status.Text = "设置暂时无法保存。";
        }

        private void SaveLayout()
        {
            layoutSaved = SaveXml(layoutPath, serializer, slots.Select(slot => slot.Setting).Concat(removedSlots.Values).ToList());
        }

        private static bool SaveXml(string path, XmlSerializer xml, object value)
        {
            string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var stream = File.Create(pending)) xml.Serialize(stream, value);
                if (File.Exists(path)) File.Replace(pending, path, null);
                else File.Move(pending, path);
                return true;
            } catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false;
            } finally {
                try { if (File.Exists(pending)) File.Delete(pending); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            grid.EndEdit();
            SaveLayout();
            if (stage != null) stage.Close();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) {
                timer.Dispose();
                settingsMenu.Dispose();
                foreach (Process process in androidWindows.Values) process.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) inputFont.Dispose();
        }
    }
}
