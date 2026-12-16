using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using RoomLibrary.Enums;

namespace CaveMap;

public record MapColors(Color Big, Color Small, Color Corridor, Color Impassable, Color Door)
{
    public static MapColors Default => new(
        Color.FromArgb(70, 70, 70),
        Color.FromArgb(128, 128, 128),
        Color.FromArgb(205, 205, 205),
        Color.Black,
        Color.FromArgb(0, 255, 0));

    public Color For(RoomKind kind) => kind switch
    {
        RoomKind.Big => Big,
        RoomKind.Small => Small,
        RoomKind.Corridor => Corridor,
        _ => Impassable,
    };
}

public class MainForm : Form
{
    static readonly Color PanelColor = Color.FromArgb(195, 195, 195);
    const int ExportCellSize = 20;

    readonly MapPanel _mapPanel = new();
    readonly Panel _sidePanel = new() { BackColor = PanelColor, AutoScroll = true };
    readonly FlowLayoutPanel _leftColumn = Column();
    readonly FlowLayoutPanel _rightColumn = Column();

    readonly Setting _mapSize = new("Map size", 20, 50, CaveSettings.Default.MapSize);
    readonly Setting _bigSize = new("Big room size", 7, 13, CaveSettings.Default.BigRoomSize);
    readonly Setting _smallCount = new("Number of small rooms", 4, 10, CaveSettings.Default.SmallRoomCount);
    readonly Setting _smallSize = new("Small room size", 2, 5, CaveSettings.Default.SmallRoomSize);
    readonly Setting _impassablePercent = new("Max impassable (% of map)", 50, 100, CaveSettings.Default.ImpassablePercent);

    readonly CheckBox _doorsOnAllSides = Check("Doors on every side of big and small rooms",
        "Checked: small rooms get 1 door on each side, the big room 2. Unchecked: small rooms get 1 door on 1 side, the big room 2 doors on each of 2 opposite sides.");
    readonly CheckBox _onlyRoomDoors = Check("Only show doors of big and small rooms",
        "Unchecked: every door is shown, corridors included.");
    readonly CheckBox _tryAllPlacements = Check("Try every free cell for impassable rooms",
        "Unchecked: only one random cell is tried per step. Much faster, but fewer impassable rooms.");

    readonly SegmenterPicker _segmenter = new();

    readonly ColorSetting _bigColor = new("Big rooms", MapColors.Default.Big);
    readonly ColorSetting _smallColor = new("Small rooms", MapColors.Default.Small);
    readonly ColorSetting _corridorColor = new("Corridors", MapColors.Default.Corridor);
    readonly ColorSetting _impassableColor = new("Impassable", MapColors.Default.Impassable);
    readonly ColorSetting _doorColor = new("Doors", MapColors.Default.Door);

    readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 12, 3, 3), MaximumSize = new Size(300, 0) };
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 350 };
    readonly System.Windows.Forms.Timer _progressTimer = new() { Interval = 100 };

    CaveFloor? _building;
    CancellationTokenSource? _cancel;
    bool _suppressChanges;

    public MainForm()
    {
        Text = "Cave Map";
        FormBorderStyle = FormBorderStyle.None;
        WindowState = FormWindowState.Maximized;
        BackColor = PanelColor;
        Font = new Font("Segoe UI", 11f);
        DoubleBuffered = true;

        _mapPanel.Colors = CurrentColors;

        foreach (var setting in new[] { _mapSize, _bigSize, _smallCount, _smallSize, _impassablePercent })
        {
            _leftColumn.Controls.Add(setting);
            setting.ValueChanged += (_, _) => ScheduleRegenerate();
        }

        _doorsOnAllSides.Checked = CaveSettings.Default.DoorsOnAllSides;
        _tryAllPlacements.Checked = CaveSettings.Default.TryAllImpassablePlacements;
        foreach (var check in new[] { _doorsOnAllSides, _tryAllPlacements })
        {
            _leftColumn.Controls.Add(check);
            _leftColumn.Controls.Add(Note((string)check.Tag!));
            check.CheckedChanged += (_, _) => ScheduleRegenerate();
        }

        // Display only: redraws, never regenerates.
        _onlyRoomDoors.Checked = true;
        _leftColumn.Controls.Add(_onlyRoomDoors);
        _leftColumn.Controls.Add(Note((string)_onlyRoomDoors.Tag!));
        _onlyRoomDoors.CheckedChanged += (_, _) => _mapPanel.Invalidate();
        _mapPanel.ShowAllDoors = () => !_onlyRoomDoors.Checked;

        _leftColumn.Controls.Add(Heading("Segmentation"));
        _leftColumn.Controls.Add(_segmenter);
        _segmenter.Value = CaveSettings.Default.Segmenter;
        _segmenter.ValueChanged += (_, _) => ScheduleRegenerate();

        _rightColumn.Controls.Add(Heading("Colors", top: 3));
        foreach (var color in new[] { _bigColor, _smallColor, _corridorColor, _impassableColor, _doorColor })
        {
            _rightColumn.Controls.Add(color);
            color.ColorChanged += (_, _) => _mapPanel.Invalidate();
        }

        _rightColumn.Controls.Add(Heading(""));
        _rightColumn.Controls.Add(MakeButton("Generate new map", (_, _) => Regenerate()));
        _rightColumn.Controls.Add(MakeButton("Reset values", (_, _) => ResetValues()));
        _rightColumn.Controls.Add(MakeButton("Export PNG…", (_, _) => ExportPng()));
        _rightColumn.Controls.Add(_status);
        _rightColumn.Controls.Add(new Label { AutoSize = true, Text = "Esc closes the window", ForeColor = Color.FromArgb(80, 80, 80), Margin = new Padding(3, 24, 3, 3) });

        _sidePanel.Controls.Add(_leftColumn);
        _sidePanel.Controls.Add(_rightColumn);
        Controls.Add(_mapPanel);
        Controls.Add(_sidePanel);

        _debounce.Tick += (_, _) => { _debounce.Stop(); Regenerate(); };
        _progressTimer.Tick += (_, _) => ShowProgress();
        Shown += (_, _) => Regenerate();
    }

    MapColors CurrentColors() => new(_bigColor.Value, _smallColor.Value, _corridorColor.Value, _impassableColor.Value, _doorColor.Value);

    CaveSettings CurrentSettings() => new(
        _mapSize.Value, _bigSize.Value, _smallCount.Value, _smallSize.Value, _impassablePercent.Value,
        _doorsOnAllSides.Checked, _tryAllPlacements.Checked, _segmenter.Value);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // Square map on the left, as tall as the screen; settings fill the rest in two columns.
        int side = Math.Min(ClientSize.Height, ClientSize.Width - 900);
        _mapPanel.Bounds = new Rectangle(0, 0, Math.Max(side, 0), ClientSize.Height);
        _sidePanel.Bounds = new Rectangle(_mapPanel.Right, 0, ClientSize.Width - _mapPanel.Right, ClientSize.Height);
        _leftColumn.Location = new Point(0, 0);
        _rightColumn.Location = new Point(_leftColumn.Right + 8, 0);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    void ScheduleRegenerate()
    {
        if (_suppressChanges) return;
        _debounce.Stop();
        _debounce.Start();
    }

    async void Regenerate()
    {
        // A new generation abandons the one still running: it is cancelled, and its result is ignored.
        _cancel?.Cancel();
        var cancel = _cancel = new CancellationTokenSource();
        var settings = CurrentSettings();
        SetStatus("Generating…", Color.Black);
        _mapPanel.SetMap(null, settings.MapSize);
        _mapPanel.ConstructedPercent = 0;
        _mapPanel.Busy = true;

        var floor = _building = new CaveFloor(settings, cancel.Token);
        _progressTimer.Start();
        Exception? error = null;
        try
        {
            await Task.Run(floor.ConstructHouse);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        if (cancel.IsCancellationRequested) return;

        _progressTimer.Stop();
        ShowProgress();
        _building = null;
        _mapPanel.Busy = false;

        // On failure, show whatever was built before construction stopped.
        _mapPanel.SetMap(floor.Rooms, settings.MapSize);
        if (error is null)
        {
            SetStatus("", Color.Black);
        }
        else
        {
            string hint = error is RoomLibrary.Exceptions.CriticalRoomNotPlacedException
                ? " (the big and small rooms don't all fit: try a larger map, or fewer or smaller rooms)"
                : "";
            SetStatus("Map not generated: " + error.Message + hint, Color.Red);
        }
    }

    // Polled while the floor is built on a worker thread; it only reads the library's room count.
    void ShowProgress()
    {
        if (_building is not null) _mapPanel.ConstructedPercent = _building.ConstructionPercentage;
    }

    void ResetValues()
    {
        var defaults = CaveSettings.Default;
        _suppressChanges = true;
        _mapSize.Value = defaults.MapSize;
        _bigSize.Value = defaults.BigRoomSize;
        _smallCount.Value = defaults.SmallRoomCount;
        _smallSize.Value = defaults.SmallRoomSize;
        _impassablePercent.Value = defaults.ImpassablePercent;
        _doorsOnAllSides.Checked = defaults.DoorsOnAllSides;
        _tryAllPlacements.Checked = defaults.TryAllImpassablePlacements;
        _segmenter.Value = defaults.Segmenter;
        _onlyRoomDoors.Checked = true;
        _bigColor.Value = MapColors.Default.Big;
        _smallColor.Value = MapColors.Default.Small;
        _corridorColor.Value = MapColors.Default.Corridor;
        _impassableColor.Value = MapColors.Default.Impassable;
        _doorColor.Value = MapColors.Default.Door;
        _suppressChanges = false;
        _debounce.Stop();
        _mapPanel.Invalidate();
        Regenerate();
    }

    void ExportPng()
    {
        if (_mapPanel.Rooms is null)
        {
            SetStatus("Nothing to export: no map has been generated.", Color.Red);
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "PNG image (*.png)|*.png",
            FileName = "cave-map.png",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            int pixels = _mapPanel.MapSize * ExportCellSize;
            using var bitmap = new Bitmap(pixels, pixels);
            using (var g = Graphics.FromImage(bitmap))
                MapPanel.Render(g, new Rectangle(0, 0, pixels, pixels), _mapPanel.Rooms, _mapPanel.MapSize, CurrentColors(), !_onlyRoomDoors.Checked);
            bitmap.Save(dialog.FileName, ImageFormat.Png);
            SetStatus("Exported to " + dialog.FileName, Color.Black);
        }
        catch (Exception ex)
        {
            SetStatus("Export failed: " + ex.Message, Color.Red);
        }
    }

    void SetStatus(string text, Color color)
    {
        _status.Text = text;
        _status.ForeColor = color;
    }

    static FlowLayoutPanel Column() => new()
    {
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoSize = true,
        Padding = new Padding(24, 24, 8, 24),
    };

    static Label Heading(string text, int top = 18) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Segoe UI", 12f, FontStyle.Bold),
        Margin = new Padding(3, top, 3, 6),
    };

    // The explanation is kept in Tag and shown as a note under the checkbox.
    static CheckBox Check(string text, string explanation) =>
        new() { Text = text, Tag = explanation, AutoSize = true, Margin = new Padding(3, 6, 3, 0) };

    static Label Note(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(400, 0),
        ForeColor = Color.FromArgb(70, 70, 70),
        Font = new Font("Segoe UI", 9.5f),
        Margin = new Padding(24, 0, 3, 8),
    };

    static Button MakeButton(string text, EventHandler onClick)
    {
        var button = new Button
        {
            Text = text,
            Size = new Size(220, 44),
            BackColor = Color.FromArgb(128, 128, 128),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(3, 6, 3, 6),
        };
        button.FlatAppearance.BorderColor = Color.Black;
        button.FlatAppearance.BorderSize = 2;
        button.Click += onClick;
        return button;
    }
}

/// <summary>A labelled slider for one whole-number setting.</summary>
class Setting : Panel
{
    readonly TrackBar _slider;
    readonly Label _label;
    readonly string _name;

    public event EventHandler? ValueChanged;

    public Setting(string name, int min, int max, int value)
    {
        _name = name;
        Size = new Size(420, 82);
        Margin = new Padding(3, 3, 3, 6);
        _label = new Label { AutoSize = true, Location = new Point(0, 0) };
        _slider = new TrackBar
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            TickFrequency = 1,
            SmallChange = 1,
            LargeChange = 1,
            Location = new Point(0, 26),
            Width = 400,
            BackColor = Color.FromArgb(195, 195, 195),
        };
        _slider.ValueChanged += (_, _) => { UpdateLabel(); ValueChanged?.Invoke(this, EventArgs.Empty); };
        Controls.Add(_label);
        Controls.Add(_slider);
        UpdateLabel();
    }

    public int Value
    {
        get => _slider.Value;
        set => _slider.Value = value;
    }

    void UpdateLabel() => _label.Text = $"{_name}: {_slider.Value}   ({_slider.Minimum}–{_slider.Maximum})";
}

/// <summary>Picks a segmenter, plus the threshold and split type for the Dimensions and Area segmenters.</summary>
class SegmenterPicker : FlowLayoutPanel
{
    static readonly (SegmenterKind Kind, string Text)[] Kinds =
    [
        (SegmenterKind.None, "None (never split)"),
        (SegmenterKind.Full, "Full"),
        (SegmenterKind.Partial, "Partial"),
        (SegmenterKind.Star, "Star"),
        (SegmenterKind.Dimensions, "Dimensions (split if a side > N)"),
        (SegmenterKind.Area, "Area (split if area > N)"),
    ];
    static readonly SegmentationType[] SplitTypes = [SegmentationType.Full, SegmentationType.Partial, SegmentationType.Star];

    readonly ComboBox _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 400 };
    readonly NumericUpDown _threshold = new() { Minimum = 1, Maximum = 2500, Width = 90 };
    readonly ComboBox _splitType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    readonly FlowLayoutPanel _extra = new() { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };

    public event EventHandler? ValueChanged;

    public SegmenterPicker()
    {
        AutoSize = true;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;

        _kind.Items.AddRange(Kinds.Select(k => (object)k.Text).ToArray());
        _splitType.Items.AddRange(SplitTypes.Select(t => (object)t.ToString()).ToArray());

        _extra.Controls.Add(new Label { Text = "N:", AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        _extra.Controls.Add(_threshold);
        _extra.Controls.Add(new Label { Text = "Split type:", AutoSize = true, Margin = new Padding(16, 6, 3, 3) });
        _extra.Controls.Add(_splitType);

        Controls.Add(_kind);
        Controls.Add(_extra);

        _kind.SelectedIndexChanged += (_, _) => { UpdateExtra(); Changed(); };
        _threshold.ValueChanged += (_, _) => Changed();
        _splitType.SelectedIndexChanged += (_, _) => Changed();
    }

    public SegmenterChoice Value
    {
        get => new(Kinds[Math.Max(_kind.SelectedIndex, 0)].Kind, (int)_threshold.Value, SplitTypes[Math.Max(_splitType.SelectedIndex, 0)]);
        set
        {
            _kind.SelectedIndex = Array.FindIndex(Kinds, k => k.Kind == value.Kind);
            _threshold.Value = Math.Clamp(value.Threshold, (int)_threshold.Minimum, (int)_threshold.Maximum);
            _splitType.SelectedIndex = Array.IndexOf(SplitTypes, value.Type);
            UpdateExtra();
        }
    }

    void UpdateExtra() => _extra.Visible = Value.Kind is SegmenterKind.Dimensions or SegmenterKind.Area;

    void Changed() => ValueChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>A color swatch button that opens a color picker.</summary>
class ColorSetting : FlowLayoutPanel
{
    readonly Button _swatch;

    public event EventHandler? ColorChanged;

    public ColorSetting(string name, Color color)
    {
        AutoSize = true;
        FlowDirection = FlowDirection.LeftToRight;
        WrapContents = false;
        Margin = new Padding(3, 2, 3, 2);
        _swatch = new Button
        {
            Size = new Size(56, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = color,
            Cursor = Cursors.Hand,
        };
        _swatch.FlatAppearance.BorderColor = Color.Black;
        _swatch.Click += (_, _) => PickColor();
        Controls.Add(_swatch);
        Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(8, 6, 3, 3) });
    }

    public Color Value
    {
        get => _swatch.BackColor;
        set
        {
            _swatch.BackColor = value;
            _swatch.FlatAppearance.MouseOverBackColor = value;
            ColorChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    void PickColor()
    {
        using var dialog = new ColorDialog { Color = Value, FullOpen = true };
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) Value = dialog.Color;
    }
}

/// <summary>Draws the generated map inside a white square with a black frame, and how much of it is constructed.</summary>
class MapPanel : Panel
{
    const int CaptionHeight = 44;

    public List<CavePlacement>? Rooms { get; private set; }
    public int MapSize { get; private set; }
    public Func<MapColors> Colors { get; set; } = () => MapColors.Default;
    public Func<bool> ShowAllDoors { get; set; } = () => false;

    bool _busy;
    public bool Busy
    {
        get => _busy;
        set { _busy = value; Invalidate(); }
    }

    float _constructedPercent;
    public float ConstructedPercent
    {
        get => _constructedPercent;
        set { _constructedPercent = value; Invalidate(); }
    }

    public MapPanel()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(195, 195, 195);
    }

    public void SetMap(List<CavePlacement>? rooms, int mapSize)
    {
        Rooms = rooms;
        MapSize = mapSize;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        const int frame = 6;
        int side = Math.Min(Width, Height - CaptionHeight);
        var outer = new Rectangle(0, 0, side, side);
        // The gap between the map and the frame reads as more impassable rock.
        using (var gap = new SolidBrush(Rooms is null ? Color.White : Colors().Impassable))
            e.Graphics.FillRectangle(gap, outer);
        using (var pen = new Pen(Color.Black, frame) { Alignment = PenAlignment.Inset })
            e.Graphics.DrawRectangle(pen, outer);

        var inner = Rectangle.Inflate(outer, -frame - 8, -frame - 8);
        if (Rooms is not null) Render(e.Graphics, inner, Rooms, MapSize, Colors(), ShowAllDoors());

        if (Busy)
        {
            using var veil = new SolidBrush(Color.FromArgb(150, Color.White));
            e.Graphics.FillRectangle(veil, inner);
            using var font = new Font("Segoe UI", 20f);
            TextRenderer.DrawText(e.Graphics, $"Generating… {ConstructedPercent:0}%", font, inner, Color.Black,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        var caption = new Rectangle(frame + 8, side, side - 2 * (frame + 8), CaptionHeight);
        using var captionFont = new Font("Segoe UI", 13f);
        TextRenderer.DrawText(e.Graphics, $"Cave constructed: {ConstructedPercent:0.#}%", captionFont, caption, Color.Black,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
    }

    public static void Render(Graphics g, Rectangle area, List<CavePlacement> rooms, int mapSize, MapColors colors, bool allDoors)
    {
        float cell = (float)area.Width / mapSize;
        g.SmoothingMode = SmoothingMode.None;
        g.FillRectangle(Brushes.White, area);

        // Snap to whole pixels so neighbouring cells meet without seams.
        int X(float cells) => area.X + (int)Math.Round(cells * cell);
        int Y(float cells) => area.Y + (int)Math.Round(cells * cell);

        // Walls and doors are bars of the same thickness, centred on the edge between two cells.
        int wall = Math.Max(2, (int)Math.Round(cell / 10));
        int doorLength = Math.Max(1, (int)(cell / 2));
        Rectangle HorizontalBar(float x0, float x1, float y) => new(X(x0) - wall / 2, Y(y) - wall / 2, X(x1) - X(x0) + wall, wall);
        Rectangle VerticalBar(float x, float y0, float y1) => new(X(x) - wall / 2, Y(y0) - wall / 2, wall, Y(y1) - Y(y0) + wall);

        foreach (var room in rooms)
        {
            var s = room.RoomSpace;
            using var brush = new SolidBrush(colors.For(room.Kind));
            g.FillRectangle(brush, Rectangle.FromLTRB(X(s.Left), Y(s.Top), X(s.Right), Y(s.Bottom)));
        }

        // Walls go on after every fill, so a neighbouring cell can't cover their outer half.
        // When all doors are shown, corridors get walls too; they go first so room walls stay on top.
        var walled = rooms
            .Where(r => r.Kind is RoomKind.Big or RoomKind.Small || (allDoors && r.Kind == RoomKind.Corridor))
            .OrderBy(r => r.Kind == RoomKind.Corridor ? 0 : 1);
        foreach (var room in walled)
        {
            var s = room.RoomSpace;
            using var wallBrush = new SolidBrush(ControlPaint.Dark(colors.For(room.Kind), 0.3f));
            g.FillRectangle(wallBrush, HorizontalBar(s.Left, s.Right, s.Top));
            g.FillRectangle(wallBrush, HorizontalBar(s.Left, s.Right, s.Bottom));
            g.FillRectangle(wallBrush, VerticalBar(s.Left, s.Top, s.Bottom));
            g.FillRectangle(wallBrush, VerticalBar(s.Right, s.Top, s.Bottom));
        }

        // A door belongs to an edge; rooms on both sides of an edge both report it, so collect edges once.
        var doors = new HashSet<(bool Horizontal, int X, int Y)>();
        foreach (var room in rooms.Where(r => allDoors || r.Kind is RoomKind.Big or RoomKind.Small))
        {
            var s = room.RoomSpace;
            for (int i = 0; i < s.Width; i++)
            {
                if (room.GetWall(Direction.North, i) == WallType.Door) doors.Add((true, s.Left + i, s.Top));
                if (room.GetWall(Direction.South, i) == WallType.Door) doors.Add((true, s.Left + i, s.Bottom));
            }
            for (int i = 0; i < s.Height; i++)
            {
                if (room.GetWall(Direction.West, i) == WallType.Door) doors.Add((false, s.Left, s.Top + i));
                if (room.GetWall(Direction.East, i) == WallType.Door) doors.Add((false, s.Right, s.Top + i));
            }
        }

        // Each door is as thick as a wall and half a segment long, centred on its segment.
        using var doorBrush = new SolidBrush(colors.Door);
        foreach (var (horizontal, x, y) in doors)
        {
            var door = horizontal
                ? new Rectangle(X(x + 0.5f) - doorLength / 2, Y(y) - wall / 2, doorLength, wall)
                : new Rectangle(X(x) - wall / 2, Y(y + 0.5f) - doorLength / 2, wall, doorLength);
            g.FillRectangle(doorBrush, door);
        }
    }
}
