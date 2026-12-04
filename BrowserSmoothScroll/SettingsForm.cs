namespace BrowserSmoothScroll;

/// <summary>
/// Settings window.
///
/// Laid out as the reference sheet: one row per value — label, input, the shipped default in
/// italic cyan, and a plain-language hint in grey. Arrow-key step sits in its own group below
/// a wider gap. A preset selector applies a whole tuning at once without leaving the dialog;
/// every value stays editable afterwards.
/// </summary>
internal sealed class SettingsForm : Form
{
    private static readonly Color LabelColor = Color.FromArgb(51, 51, 51);
    private static readonly Color DefaultColor = Color.FromArgb(0, 174, 239);
    private static readonly Color HintColor = Color.FromArgb(128, 128, 128);
    private static readonly Font ValueFont = new("Segoe UI", 10.5f, FontStyle.Regular);
    private static readonly Font NoteFont = new("Segoe UI", 9f, FontStyle.Italic);
    private static readonly Font HintFont = new("Segoe UI", 9f, FontStyle.Regular);

    private readonly CheckBox _enabledCheckBox = new() { Text = "Enabled", AutoSize = true };
    private readonly CheckBox _autoStartCheckBox = new() { Text = "Auto start on login", AutoSize = true };
    private readonly CheckBox _allAppsCheckBox = new() { Text = "Enable for all apps by default", AutoSize = true };
    private readonly CheckBox _bounceCheckBox = new() { Text = "Boundary bounce (phone-style edge spring)", AutoSize = true };
    private readonly CheckBox _pauseCtrlCheckBox = new() { Text = "Pause while Ctrl is held (zoom passes through)", AutoSize = true };
    private readonly CheckBox _pauseAltCheckBox = new() { Text = "Pause while Alt is held", AutoSize = true };
    private readonly CheckBox _zoomSurfaceCheckBox = new() { Text = "Pause on surfaces that zoom instead of scrolling", AutoSize = true };
    private readonly CheckBox _extensionCheckBox = new() { Text = "Stand down when the extension is running in the browser", AutoSize = true };
    private readonly Label _processListLabel = new() { Text = "Process allow list (comma):", AutoSize = true };
    private readonly TextBox _processListTextBox = new() { Width = 300 };
    private readonly Label _blockListLabel = new() { Text = "Process block list (comma):", AutoSize = true };
    private readonly TextBox _blockListTextBox = new() { Width = 300 };

    private readonly NumericUpDown _stepSizeUpDown = NewNumeric(20, 600);
    private readonly NumericUpDown _animationTimeUpDown = NewNumeric(40, 2000);
    private readonly NumericUpDown _accelerationMaxUpDown = NewNumeric(1, 20);
    private readonly NumericUpDown _accelerationDeltaUpDown = NewNumeric(0, 500);
    private readonly NumericUpDown _tailToHeadUpDown = NewNumeric(1, 10);
    private readonly NumericUpDown _arrowKeyStepUpDown = NewNumeric(10, 1000);

    private readonly ComboBox _presetCombo = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 170,
        Font = ValueFont
    };

    public AppSettings? UpdatedSettings { get; private set; }

    public SettingsForm(AppSettings currentSettings)
    {
        Text = "Browser Smooth Scroll";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(780, 800);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.White;

        BuildUi();
        LoadFromSettings(currentSettings);
        UpdateListVisibility();

        _allAppsCheckBox.CheckedChanged += (_, _) => UpdateListVisibility();
        _presetCombo.SelectedIndexChanged += (_, _) => ApplySelectedPreset();
    }

    private void UpdateListVisibility()
    {
        var allApps = _allAppsCheckBox.Checked;
        _processListLabel.Visible = !allApps;
        _processListTextBox.Visible = !allApps;
        _blockListLabel.Visible = allApps;
        _blockListTextBox.Visible = allApps;
    }

    private void BuildUi()
    {
        var buttonRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Bottom,
            AutoSize = true,
            Padding = new Padding(18, 12, 18, 12),
            BackColor = Color.FromArgb(250, 250, 250)
        };

        var saveButton = new Button { Text = "Save", AutoSize = true, MinimumSize = new Size(88, 32), DialogResult = DialogResult.OK };
        saveButton.Click += (_, _) => SaveAndClose();
        var cancelButton = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(88, 32), DialogResult = DialogResult.Cancel };
        cancelButton.Click += (_, _) => Close();
        var resetButton = new Button { Text = "Defaults", AutoSize = true, MinimumSize = new Size(88, 32) };
        resetButton.Click += (_, _) => LoadFromSettings(new AppSettings());

        buttonRow.Controls.Add(saveButton);
        buttonRow.Controls.Add(cancelButton);
        buttonRow.Controls.Add(resetButton);
        AcceptButton = saveButton;
        CancelButton = cancelButton;

        var content = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(24, 20, 24, 20), BackColor = Color.White };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            BackColor = Color.White
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        // Preset row -------------------------------------------------------------
        var presetRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 18) };
        presetRow.Controls.Add(new Label
        {
            Text = "Preset",
            AutoSize = true,
            ForeColor = LabelColor,
            Font = ValueFont,
            Margin = new Padding(0, 6, 12, 0)
        });

        foreach (var preset in Presets.All)
        {
            _presetCombo.Items.Add(preset.Name);
        }

        presetRow.Controls.Add(_presetCombo);
        root.Controls.Add(presetRow, 0, 0);

        // Tuning table -----------------------------------------------------------
        var tuning = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            Margin = new Padding(0),
            BackColor = Color.White
        };
        tuning.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
        tuning.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        tuning.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175));
        tuning.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var d = Presets.Default;
        AddRow(tuning, 0, "Step size [px]", _stepSizeUpDown, $"Default value: {d.StepSize}", "(how much)");
        AddRow(tuning, 1, "Animation time [ms]", _animationTimeUpDown, $"Default value: {d.AnimationTimeMs}", "(how quick)");
        AddRow(tuning, 2, "Acceleration max [x]", _accelerationMaxUpDown, $"Default value: {d.AccelerationMax}", "(how swift)");
        AddRow(tuning, 3, "Acceleration delta [ms]", _accelerationDeltaUpDown, $"Default value: {d.AccelerationDeltaMs}", "(time between scroll events)");
        AddRow(tuning, 4, "Pulse scale [x]", _tailToHeadUpDown, $"Default value: {d.TailToHeadRatio}", "(ratio of \"tail\" to \"acceleration\")");

        // Arrow keys sit past a wider gap, exactly as in the reference sheet.
        tuning.RowCount++;
        tuning.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        AddRow(tuning, 6, "Arrow key step size [px]", _arrowKeyStepUpDown, $"Default value: {d.ArrowKeyStepSize}", null);

        root.Controls.Add(tuning, 0, 1);

        // Profile group ----------------------------------------------------------
        var profile = CreateGroup("Profile");
        var profileFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            BackColor = Color.White
        };

        foreach (var box in new[]
                 {
                     _enabledCheckBox, _autoStartCheckBox, _allAppsCheckBox, _bounceCheckBox,
                     _pauseCtrlCheckBox, _pauseAltCheckBox, _zoomSurfaceCheckBox, _extensionCheckBox
                 })
        {
            box.ForeColor = LabelColor;
            box.Margin = new Padding(0, 0, 0, 7);
            profileFlow.Controls.Add(box);
        }

        var lists = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Width = 620, Margin = new Padding(0, 10, 0, 0) };
        lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _processListLabel.ForeColor = LabelColor;
        _blockListLabel.ForeColor = LabelColor;
        _processListTextBox.Dock = DockStyle.Fill;
        _blockListTextBox.Dock = DockStyle.Fill;
        lists.Controls.Add(_processListLabel, 0, 0);
        lists.Controls.Add(_processListTextBox, 0, 1);
        lists.Controls.Add(_blockListLabel, 0, 2);
        lists.Controls.Add(_blockListTextBox, 0, 3);
        profileFlow.Controls.Add(lists);
        profile.Controls.Add(profileFlow);
        root.Controls.Add(profile, 0, 2);

        content.Controls.Add(root);
        Controls.Add(content);
        Controls.Add(buttonRow);
    }

    private static GroupBox CreateGroup(string title) => new()
    {
        Text = title,
        Dock = DockStyle.Top,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ForeColor = LabelColor,
        Padding = new Padding(14, 10, 14, 14),
        Margin = new Padding(0, 16, 0, 0),
        BackColor = Color.White
    };

    private static NumericUpDown NewNumeric(int min, int max) => new()
    {
        Minimum = min,
        Maximum = max,
        Width = 88,
        Font = ValueFont,
        TextAlign = HorizontalAlignment.Center,
        BorderStyle = BorderStyle.FixedSingle
    };

    private static void AddRow(
        TableLayoutPanel table,
        int row,
        string labelText,
        Control input,
        string defaultText,
        string? hint)
    {
        table.RowCount = Math.Max(table.RowCount, row + 1);
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        table.Controls.Add(new Label
        {
            Text = labelText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = LabelColor,
            Font = ValueFont,
            Margin = new Padding(0, 0, 10, 0)
        }, 0, row);

        input.Anchor = AnchorStyles.Left;
        input.Margin = new Padding(0, 3, 10, 3);
        table.Controls.Add(input, 1, row);

        table.Controls.Add(new Label
        {
            Text = defaultText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = DefaultColor,
            Font = NoteFont,
            Margin = new Padding(0, 0, 12, 0)
        }, 2, row);

        if (hint is not null)
        {
            table.Controls.Add(new Label
            {
                Text = hint,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = HintColor,
                Font = HintFont,
                Margin = new Padding(0)
            }, 3, row);
        }
    }

    private void ApplySelectedPreset()
    {
        if (_presetCombo.SelectedIndex < 0 || _presetCombo.SelectedIndex >= Presets.All.Length)
        {
            return;
        }

        var preset = Presets.All[_presetCombo.SelectedIndex];
        _stepSizeUpDown.Value = preset.StepSize;
        _animationTimeUpDown.Value = preset.AnimationTimeMs;
        _accelerationMaxUpDown.Value = preset.AccelerationMax;
        _accelerationDeltaUpDown.Value = preset.AccelerationDeltaMs;
        _tailToHeadUpDown.Value = preset.TailToHeadRatio;
        _arrowKeyStepUpDown.Value = preset.ArrowKeyStepSize;
    }

    private void LoadFromSettings(AppSettings settings)
    {
        settings.Normalize();
        _enabledCheckBox.Checked = settings.Enabled;
        _autoStartCheckBox.Checked = settings.AutoStartOnLogin;
        _allAppsCheckBox.Checked = settings.EnableForAllAppsByDefault;
        _bounceCheckBox.Checked = settings.BoundaryBounce;
        _pauseCtrlCheckBox.Checked = settings.PauseWhileCtrlHeld;
        _pauseAltCheckBox.Checked = settings.PauseWhileAltHeld;
        _zoomSurfaceCheckBox.Checked = settings.DetectZoomSurfaces;
        _extensionCheckBox.Checked = settings.RespectBrowserExtension;
        _processListTextBox.Text = settings.ProcessAllowList;
        _blockListTextBox.Text = settings.ProcessBlockList;
        _stepSizeUpDown.Value = Clamp(_stepSizeUpDown, settings.StepSize);
        _animationTimeUpDown.Value = Clamp(_animationTimeUpDown, settings.AnimationTimeMs);
        _accelerationMaxUpDown.Value = Clamp(_accelerationMaxUpDown, settings.AccelerationMax);
        _accelerationDeltaUpDown.Value = Clamp(_accelerationDeltaUpDown, settings.AccelerationDeltaMs);
        _tailToHeadUpDown.Value = Clamp(_tailToHeadUpDown, settings.TailToHeadRatio);
        _arrowKeyStepUpDown.Value = Clamp(_arrowKeyStepUpDown, settings.ArrowKeyStepSize);
        SelectMatchingPreset(settings);
    }

    private static decimal Clamp(NumericUpDown box, int value) =>
        Math.Clamp(value, (int)box.Minimum, (int)box.Maximum);

    private void SelectMatchingPreset(AppSettings settings)
    {
        for (var i = 0; i < Presets.All.Length; i++)
        {
            var p = Presets.All[i];
            if (p.StepSize == settings.StepSize &&
                p.AnimationTimeMs == settings.AnimationTimeMs &&
                p.AccelerationMax == settings.AccelerationMax &&
                p.AccelerationDeltaMs == settings.AccelerationDeltaMs &&
                p.TailToHeadRatio == settings.TailToHeadRatio &&
                p.ArrowKeyStepSize == settings.ArrowKeyStepSize)
            {
                _presetCombo.SelectedIndex = i;
                return;
            }
        }

        _presetCombo.SelectedIndex = -1;
    }

    private void SaveAndClose()
    {
        var updated = new AppSettings
        {
            Enabled = _enabledCheckBox.Checked,
            AutoStartOnLogin = _autoStartCheckBox.Checked,
            EnableForAllAppsByDefault = _allAppsCheckBox.Checked,
            BoundaryBounce = _bounceCheckBox.Checked,
            PauseWhileCtrlHeld = _pauseCtrlCheckBox.Checked,
            PauseWhileAltHeld = _pauseAltCheckBox.Checked,
            DetectZoomSurfaces = _zoomSurfaceCheckBox.Checked,
            RespectBrowserExtension = _extensionCheckBox.Checked,
            ZoomPauseReleaseHoldMs = 200,
            ProcessAllowList = _processListTextBox.Text,
            ProcessBlockList = _blockListTextBox.Text,
            StepSize = decimal.ToInt32(_stepSizeUpDown.Value),
            AnimationTimeMs = decimal.ToInt32(_animationTimeUpDown.Value),
            AccelerationMax = decimal.ToInt32(_accelerationMaxUpDown.Value),
            AccelerationDeltaMs = decimal.ToInt32(_accelerationDeltaUpDown.Value),
            TailToHeadRatio = decimal.ToInt32(_tailToHeadUpDown.Value),
            ArrowKeyStepSize = decimal.ToInt32(_arrowKeyStepUpDown.Value),
            AnimationEasing = true,
            ShiftKeyHorizontalScrolling = true,
            HorizontalSmoothness = true,
            ReverseWheelDirection = false,
            DebugMode = false
        };

        updated.Normalize();
        if (!updated.EnableForAllAppsByDefault && updated.AllowedProcessNames.Length == 0)
        {
            MessageBox.Show(
                "Provide at least one process name, for example: chrome,msedge",
                "Validation",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        UpdatedSettings = updated;
        DialogResult = DialogResult.OK;
        Close();
    }
}
