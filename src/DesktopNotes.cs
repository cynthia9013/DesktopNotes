using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

class Prototype {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after,
        int x, int y, int width, int height, uint flags);

    static bool DesktopIsForeground() {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        if (foreground == GetShellWindow()) return true;
        var name = new StringBuilder(64);
        GetClassName(foreground, name, name.Capacity);
        return name.ToString() == "Progman" || name.ToString() == "WorkerW";
    }

    static void KeepVisibleOnDesktop(Window note) {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        bool raised = false;
        Action<bool> setLayer = desktop => {
            if (desktop == raised) return;
            IntPtr handle = new WindowInteropHelper(note).Handle;
            const uint keepSizePositionAndFocus = 0x0013;
            if (handle != IntPtr.Zero && SetWindowPos(handle, new IntPtr(desktop ? -1 : -2),
                0, 0, 0, 0, keepSizePositionAndFocus)) raised = desktop;
        };
        timer.Tick += (s, e) => setLayer(DesktopIsForeground());
        note.IsVisibleChanged += (s, e) => {
            if (note.IsVisible) timer.Start();
            else { timer.Stop(); setLayer(false); }
        };
        note.Closed += (s, e) => timer.Stop();
    }
    [STAThread] static int Main(string[] args) {
        bool check = args.Length == 1 && args[0] == "--check";
        try {
            if (check) return Run(true);
            using (var instance = new Mutex(false, @"Local\CodexDesktopNotePrototype")) {
                bool acquired;
                try { acquired = instance.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) {
                    if (!check) MessageBox.Show("便笺已在运行，请点击任务栏右下角的便笺图标。");
                    return check ? 1 : 0;
                }
                try { return Run(check); }
                finally { instance.ReleaseMutex(); }
            }
        } catch (Exception error) {
            if (check) File.WriteAllText("work/check-error.txt", error.ToString());
            else MessageBox.Show(error.Message, "桌面便笺");
            return 1;
        }
    }

    static Window LoadNote() {
        using (Stream layout = typeof(Prototype).Assembly.GetManifestResourceStream("Note.xaml"))
        {
            var note = (Window)XamlReader.Load(layout);
            note.FontFamily = NoteFont();
            note.FontSize = 14;
            return note;
        }
    }

    static void RestoreBounds(Window note, string path) {
        if (!File.Exists(path)) return;
        string[] fields;
        try { fields = File.ReadAllText(path).Split('|'); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        if (fields.Length != 4) return;
        var values = new double[4];
        for (int i = 0; i < values.Length; i++) {
            if (!double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])
                || double.IsNaN(values[i]) || double.IsInfinity(values[i])) return;
        }
        double left = SystemParameters.VirtualScreenLeft;
        double top = SystemParameters.VirtualScreenTop;
        double width = SystemParameters.VirtualScreenWidth;
        double height = SystemParameters.VirtualScreenHeight;
        note.Width = Math.Max(note.MinWidth, Math.Min(values[2], width));
        note.Height = Math.Max(note.MinHeight, Math.Min(values[3], height));
        note.WindowStartupLocation = WindowStartupLocation.Manual;
        note.Left = Math.Max(left, Math.Min(values[0], left + width - note.Width));
        note.Top = Math.Max(top, Math.Min(values[1], top + height - note.Height));
    }
    static BitmapImage DecodeImage(byte[] data) {
        using (var stream = new MemoryStream(data)) {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 1000;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
    static Paragraph PictureLine(BitmapImage bitmap) {
        double width = Math.Min(bitmap.Width, Math.Min(175, 130 * bitmap.Width / bitmap.Height));
        var image = new Image { Source = bitmap, Width = width, Height = width * bitmap.Height / bitmap.Width };
        return new Paragraph(new InlineUIContainer(image)) { Margin = new Thickness(0, 3, 0, 3) };
    }

    static void InsertPicture(RichTextBox editor, TextPointer caret, BitmapImage bitmap) {
        Paragraph line = caret.Paragraph ?? editor.Document.Blocks.LastBlock as Paragraph;
        var picture = PictureLine(bitmap);
        TextPointer nextLine = caret.HasValidLayout ? caret.GetLineStartPosition(1) : null;
        if (nextLine != null && nextLine.Paragraph == line && nextLine.CompareTo(line.ContentEnd) < 0)
            nextLine.InsertParagraphBreak();
        if (line == null) editor.Document.Blocks.Add(picture);
        else editor.Document.Blocks.InsertAfter(line, picture);
        var following = picture.NextBlock as Paragraph;
        if (following == null) {
            following = new Paragraph();
            editor.Document.Blocks.InsertAfter(picture, following);
        }
        editor.CaretPosition = following.ContentStart;
    }

    static TextRange NoteRange(RichTextBox editor) {
        return new TextRange(editor.Document.ContentStart, editor.Document.ContentEnd);
    }
    const string OpenTask = "☐ ";
    const string DoneTask = "☑ ";

    const double CompletedTaskGap = 256;

    static void SeparateCompletedTasks(FlowDocument document) {
        var open = new System.Collections.Generic.List<Block>();
        var completed = new System.Collections.Generic.List<Block>();
        var section = open;
        Paragraph firstCompleted = null;
        bool hasOpenTask = false;
        foreach (Block block in document.Blocks.ToArray()) {
            var line = block as Paragraph;
            var marker = line == null ? null : line.Inlines.FirstInline as Run;
            if (marker != null && (marker.Text == OpenTask || marker.Text == DoneTask)) {
                bool done = marker.Text == DoneTask;
                section = done ? completed : open;
                if (done && firstCompleted == null) firstCompleted = line;
                if (!done) hasOpenTask = true;
            }
            section.Add(block);
        }
        Block cursor = document.Blocks.FirstBlock;
        foreach (Block block in open.Concat(completed)) {
            if (block == cursor) {
                cursor = cursor.NextBlock;
                continue;
            }
            document.Blocks.Remove(block);
            if (cursor == null) document.Blocks.Add(block);
            else document.Blocks.InsertBefore(cursor, block);
        }
        foreach (Block block in open.Concat(completed)) {
            var line = block as Paragraph;
            var marker = line == null ? null : line.Inlines.FirstInline as Run;
            if (marker == null || (marker.Text != OpenTask && marker.Text != DoneTask)) continue;
            var margin = new Thickness(0, line == firstCompleted && hasOpenTask ? CompletedTaskGap : 0, 0, 7);
            if (line.Margin != margin) line.Margin = margin;
        }
    }
    static readonly string[] TaskTypes = { "立即做", "计划做", "快速处理", "以后再说" };
    const string UntypedTask = "\u2060";

    static string TaskTypeLabel(string type) {
        return ((char)(0x2061 + Array.IndexOf(TaskTypes, type))).ToString();
    }

    static string UpgradeTypeLabel(string label) {
        for (int i = 0; i < TaskTypes.Length; i++)
            if (label == "【" + TaskTypes[i] + "】 ") return TaskTypeLabel(TaskTypes[i]);
        return label == "【选分类】 " ? UntypedTask : label;
    }

    static string EncodePlanDigits(string digits) {
        return new string(digits.Select(digit => (char)(0xFE00 + digit - '0')).ToArray());
    }

    static string DecodePlanDigits(string code) {
        return new string(code.Select(digit => (char)('0' + digit - 0xFE00)).ToArray());
    }

    static string PlanCode(DateTime value, bool daily = false, DateTime? completedOn = null) {
        string digits = value.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        if (daily) digits += completedOn.HasValue
            ? completedOn.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : "00000000";
        return UntypedTask + EncodePlanDigits(digits);
    }

    const char CompletionDivider = '\uFE0F';
    const char ReminderMarker = '\uFE0E';

    static string SchedulePart(string code) {
        if (code == null) return null;
        int divider = code.IndexOf(CompletionDivider);
        return (divider < 0 ? code : code.Substring(0, divider)).TrimEnd(ReminderMarker);
    }

    sealed class CompletionRecord {
        public DateTime Day;
        public DateTime CompletedAt;
    }

    static CompletionRecord[] CompletionRecords(Run badge) {
        var records = new System.Collections.Generic.List<CompletionRecord>();
        if (badge == null) return records.ToArray();
        foreach (string stamp in badge.Text.Split(CompletionDivider).Skip(1)) {
            if ((stamp.Length != 14 && stamp.Length != 22) ||
                !stamp.All(digit => digit >= 0xFE00 && digit <= 0xFE09)) continue;
            string digits = DecodePlanDigits(stamp);
            DateTime completed;
            if (!DateTime.TryParseExact(digits.Substring(digits.Length - 14), "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out completed)) continue;
            DateTime scheduled = completed.Date;
            if (digits.Length == 22 && !DateTime.TryParseExact(digits.Substring(0, 8), "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out scheduled)) continue;
            records.Add(new CompletionRecord { Day = scheduled, CompletedAt = completed });
        }
        var previous = DailyCompletion(badge);
        if (previous.HasValue && !records.Any(record => record.Day == previous.Value.Date))
            records.Add(new CompletionRecord { Day = previous.Value.Date, CompletedAt = previous.Value });
        return records.ToArray();
    }

    static DateTime[] CompletionHistory(Run badge) {
        return CompletionRecords(badge).Where(record => record.CompletedAt != DateTime.MinValue).Select(record => record.CompletedAt).ToArray();
    }

    static string WithCompletionRecords(string schedule, System.Collections.Generic.IEnumerable<CompletionRecord> history, bool remind = false) {
        return schedule + (remind ? ReminderMarker.ToString() : "") + string.Concat(history.Select(record => CompletionDivider + EncodePlanDigits(
            record.Day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) +
            record.CompletedAt.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture))));
    }
    static DateTime? ReadPlan(string code) {
        code = SchedulePart(code);
        if (code == null || (code.Length != 13 && code.Length != 21) || code[0] != UntypedTask[0] ||
            code.Skip(1).Any(digit => digit < 0xFE00 || digit > 0xFE09)) return null;
        DateTime date;
        return DateTime.TryParseExact(DecodePlanDigits(code.Substring(1, 12)), "yyyyMMddHHmm",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ? (DateTime?)date : null;
    }

    static bool IsDaily(Run badge) {
        return badge != null && SchedulePart(badge.Text).Length == 21 && ReadPlan(badge.Text).HasValue;
    }

    static DateTime? DailyCompletion(Run badge) {
        DateTime date;
        return IsDaily(badge) && DateTime.TryParseExact(DecodePlanDigits(SchedulePart(badge.Text).Substring(13)), "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ? (DateTime?)date : null;
    }

    static bool HasReminder(Run badge) {
        return badge != null && badge.Text.IndexOf(ReminderMarker) >= 0;
    }

    static void SkipDailyOccurrence(Run badge, DateTime day) {
        var history = CompletionRecords(badge).Where(record => record.Day != day.Date).ToList();
        history.Add(new CompletionRecord { Day = day.Date, CompletedAt = DateTime.MinValue });
        badge.Text = WithCompletionRecords(SchedulePart(badge.Text), history, HasReminder(badge));
    }

    static void ChangePlan(Run badge, DateTime? value, bool daily, bool remind = false) {
        if (badge == null) return;
        var completedOn = DailyCompletion(badge);
        badge.Text = WithCompletionRecords(value.HasValue ? PlanCode(value.Value, daily, completedOn) : UntypedTask, CompletionRecords(badge), value.HasValue && remind);
    }

    static void FinishTask(RichTextBox editor, Run marker, Run badge, bool complete, DateTime? occurrence = null) {
        var now = DateTime.Now;
        bool daily = IsDaily(badge);
        DateTime? start = daily ? ReadPlan(badge.Text) : null;
        DateTime day = occurrence.GetValueOrDefault(now).Date;
        if (start.HasValue && (day < start.Value.Date || day > now.Date)) return;
        editor.BeginChange();
        try {
            if (badge != null) {
                var history = CompletionRecords(badge).ToList();
                if (daily) history.RemoveAll(record => record.Day == day);
                else if (!complete && history.Count > 0) history.Remove(history.OrderByDescending(record => record.CompletedAt).First());
                if (complete) history.Add(new CompletionRecord { Day = day, CompletedAt = now });
                DateTime? latest = daily && history.Count > 0 ? (DateTime?)history.Max(record => record.Day) : null;
                string schedule = daily ? PlanCode(start.Value, true, latest) : SchedulePart(badge.Text);
                badge.Text = WithCompletionRecords(schedule, history, HasReminder(badge));
                            }
            if (!daily) marker.Text = complete ? DoneTask : OpenTask;
        } finally { editor.EndChange(); }
    }

    static bool TryReadTime(string input, out DateTime value) {
        string normalized = input.Normalize(NormalizationForm.FormKC).Trim();
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"\s*:\s*", ":");
        return DateTime.TryParseExact(normalized, new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out value);
    }
    static void PickPlan(Window owner, DateTime? current, bool repeatsDaily, Action<DateTime?, bool, bool> save, bool reminder = false) {
        var dialog = new Window {
            Owner = owner, Title = "安排事项", Width = 290, SizeToContent = SizeToContent.Height,
            FontFamily = NoteFont(), FontSize = 14, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        var picker = new DatePicker { SelectedDate = current ?? DateTime.Today };
        panel.Children.Add(picker);
        var timeLabel = new TextBlock { Margin = new Thickness(0, 8, 0, 3) };
        panel.Children.Add(timeLabel);
        var oneTimeControls = new System.Collections.Generic.List<UIElement> { picker };
        var time = new TextBox { Text = current.HasValue && (repeatsDaily || current.Value.TimeOfDay != TimeSpan.Zero)
            ? current.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "" };
        var timePresets = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (string preset in new[] { "08:00", "09:00", "10:30", "12:00", "14:00", "18:00", "19:30", "21:00", "不设时间" }) {
            var chip = new Button { Content = preset, Margin = new Thickness(0, 0, 5, 4), Padding = new Thickness(5, 2, 5, 2) };
            chip.Click += (sender, args) => time.Text = preset == "不设时间" ? "" : preset;
            if (preset == "不设时间") oneTimeControls.Add(chip);
            timePresets.Children.Add(chip);
        }
        panel.Children.Add(timePresets);
        time.ToolTip = "也可以输入其他时间，例如 14:30";
        panel.Children.Add(time);
        var daily = new CheckBox { Content = "每天重复", IsChecked = repeatsDaily, Margin = new Thickness(0, 9, 0, 0) };
        panel.Children.Add(daily);
        var notify = new CheckBox { Content = "到点提醒", IsChecked = reminder, Margin = new Thickness(0, 5, 0, 0) };
        panel.Children.Add(notify);
        var error = new TextBlock { Foreground = Brushes.DarkRed };
        panel.Children.Add(error);
        Action<DateTime?> finish = value => { save(value, value.HasValue && daily.IsChecked == true, value.HasValue && notify.IsChecked == true); dialog.Close(); };
        var shortcuts = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (string name in new[] { "今天", "明天", "未安排", "保存" }) {
            var button = new Button { Content = name, Margin = new Thickness(0, 0, 5, 0), Padding = new Thickness(6, 3, 6, 3),
                IsDefault = name == "保存" };
            if (name == "今天" || name == "明天") oneTimeControls.Add(button);
            button.Click += (sender, args) => {
                if (name == "未安排") { finish(null); return; }
                if (name == "今天" || name == "明天") {
                    picker.SelectedDate = DateTime.Today.AddDays(name == "明天" ? 1 : 0); return;
                }
                DateTime parsed = DateTime.MinValue;
                bool repeat = daily.IsChecked == true;
                if ((!repeat && !picker.SelectedDate.HasValue) || (time.Text.Trim().Length != 0 &&
                    !TryReadTime(time.Text, out parsed))) {
                    error.Text = repeat ? "请选择每日时间，或输入 14:30 这样的时间。" : "请选择日期，时间可留空。"; return;
                }
                if ((daily.IsChecked == true || notify.IsChecked == true) && string.IsNullOrWhiteSpace(time.Text)) {
                    error.Text = "请选择一个具体时间。";
                    return;
                }
                DateTime date = repeat ? (repeatsDaily ? current.GetValueOrDefault(DateTime.Today).Date : DateTime.Today)
                    : picker.SelectedDate.Value.Date;
                finish(date + parsed.TimeOfDay);
            };
            shortcuts.Children.Add(button);
        }
        Action updateRepeatFields = () => {
            bool repeat = daily.IsChecked == true;
            foreach (var control in oneTimeControls) control.Visibility = repeat ? Visibility.Collapsed : Visibility.Visible;
            timeLabel.Text = repeat ? "每日时间" : "时间（可选）";
            error.Text = "";
        };
        daily.Checked += (sender, args) => updateRepeatFields();
        daily.Unchecked += (sender, args) => updateRepeatFields();
        updateRepeatFields();
        panel.Children.Add(shortcuts);
        dialog.Content = panel;
        dialog.ShowDialog();
    }
    static Run TypeBadge(Run marker) {
        var badge = marker == null ? null : marker.NextInline as Run;
        if (badge == null) return null;
        return SchedulePart(badge.Text) == UntypedTask || ReadPlan(badge.Text).HasValue || TaskTypes.Any(type => badge.Text == TaskTypeLabel(type)) ? badge : null;
    }

    const double HiddenMetadataFontSize = 0.1;

    static Run NewTaskBadge(string code) {
        return new Run(code) {
            FontFamily = new FontFamily("Consolas"), FontSize = HiddenMetadataFontSize, Foreground = Brushes.Transparent
        };
    }

    static Run RepairTaskBadge(Paragraph line, Run marker) {
        var badge = TypeBadge(marker);
        if (badge != null && badge.Text != UntypedTask) return badge;
        string code = null;
        var typeLabels = TaskTypes.Select(type => "【" + type + "】 ").Concat(new[] { "【选分类】 " }).ToArray();
        foreach (var run in line.Inlines.Skip(1).OfType<Run>().ToArray()) {
            if (run == badge) continue;
            int offset = run.Text.IndexOfAny(new[] { '\u2060', '\u2061', '\u2062', '\u2063', '\u2064' });
            if (offset >= 0) {
                int length = 1;
                foreach (int candidate in new[] { 21, 13 }) {
                    if (offset + candidate > run.Text.Length) continue;
                    string segment = run.Text.Substring(offset, candidate);
                    if (SchedulePart(segment).Length == candidate && ReadPlan(segment).HasValue) {
                        length = candidate;
                        break;
                    }
                }
                if (offset + length < run.Text.Length && run.Text[offset + length] == ReminderMarker) length++;
                while (offset + length < run.Text.Length && run.Text[offset + length] == CompletionDivider) {
                    int end = offset + length + 1;
                    while (end < run.Text.Length && run.Text[end] >= 0xFE00 && run.Text[end] <= 0xFE09) end++;
                    int count = end - (offset + length + 1);
                    if (count != 14 && count != 22) break;
                    length += count + 1;
                }                string found = run.Text.Substring(offset, length);
                run.Text = run.Text.Remove(offset, length);
                if (code == null || code == UntypedTask) code = found;
            } else {
                string legacy = typeLabels.FirstOrDefault(label => run.Text.StartsWith(label, StringComparison.Ordinal));
                if (legacy == null) continue;
                run.Text = run.Text.Substring(legacy.Length);
                if (code == null || code == UntypedTask) code = UpgradeTypeLabel(legacy);
            }
        }
        if (badge == null) {
            badge = NewTaskBadge(code ?? UntypedTask);
            line.Inlines.InsertAfter(marker, badge);
        } else if (code != null && code != UntypedTask) badge.Text = code;
        return badge;
    }
    static bool HandleTaskBackspace(RichTextBox editor) {
        if (!editor.Selection.IsEmpty) return false;
        var caret = editor.CaretPosition;
        var line = caret.Paragraph;
        var marker = line == null ? null : line.Inlines.FirstInline as Run;
        if (marker == null || (marker.Text != OpenTask && marker.Text != DoneTask)) return false;
        var badge = TypeBadge(marker);
        TextPointer bodyStart = badge == null ? marker.ElementEnd : badge.ElementEnd;
        if (new TextRange(bodyStart, line.ContentEnd).Text.Trim().Length > 0)
            return caret.CompareTo(bodyStart) <= 0;

        editor.BeginChange();
        try {
            Block previous = line.PreviousBlock;
            Block next = line.NextBlock;
            var blocks = editor.Document.Blocks;
            blocks.Remove(line);
            if (previous != null) editor.CaretPosition = previous.ContentEnd;
            else if (next != null) editor.CaretPosition = next.ContentStart;
            else {
                var blank = new Paragraph();
                blocks.Add(blank);
                editor.CaretPosition = blank.ContentStart;
            }
        } finally { editor.EndChange(); }
        return true;
    }
    static void NormalizeTasks(RichTextBox editor) {
        foreach (Block block in editor.Document.Blocks.ToArray()) {
            var line = block as Paragraph;
            if (line == null || line.Inlines.FirstInline is InlineUIContainer) continue;
            var marker = line.Inlines.FirstInline as Run;
            if (marker != null && marker.Text.Length > OpenTask.Length &&
                (marker.Text.StartsWith(OpenTask, StringComparison.Ordinal) || marker.Text.StartsWith(DoneTask, StringComparison.Ordinal))) {
                var body = new Run(marker.Text.Substring(OpenTask.Length));
                marker.Text = marker.Text.Substring(0, OpenTask.Length);
                line.Inlines.InsertAfter(marker, body);
            }
            if (marker == null || (marker.Text != OpenTask && marker.Text != DoneTask)) {
                if (new TextRange(line.ContentStart, line.ContentEnd).Text.Trim().Length == 0) continue;
                marker = new Run(OpenTask) { FontFamily = new System.Windows.Media.FontFamily("Segoe UI Symbol") };
                if (line.Inlines.FirstInline == null) line.Inlines.Add(marker);
                else line.Inlines.InsertBefore(line.Inlines.FirstInline, marker);
            }
            var badge = RepairTaskBadge(line, marker);
            if (badge.FontFamily.Source != "Consolas")
                badge.FontFamily = new System.Windows.Media.FontFamily("Consolas");
            if (IsDaily(badge)) {
                string state = CompletionRecords(badge).Any(record => record.Day == DateTime.Today && record.CompletedAt != DateTime.MinValue) && ReadPlan(badge.Text).Value.Date <= DateTime.Today
                    ? DoneTask : OpenTask;
                if (marker.Text != state) marker.Text = state;
            }
            bool done = marker.Text == DoneTask;
                        if (marker.TextDecorations != null && marker.TextDecorations.Count > 0)
                marker.TextDecorations = null;
            if (marker.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue)
                marker.ClearValue(TextElement.ForegroundProperty);
            if (badge.FontSize != HiddenMetadataFontSize) badge.FontSize = HiddenMetadataFontSize;
            if (badge.Foreground != Brushes.Transparent) badge.Foreground = Brushes.Transparent;
            if (badge.ReadLocalValue(TextElement.BackgroundProperty) != DependencyProperty.UnsetValue)
                badge.ClearValue(TextElement.BackgroundProperty);
            if (badge.TextDecorations != null && badge.TextDecorations.Count > 0) badge.TextDecorations = null;
            foreach (Inline text in line.Inlines.Skip(2).ToArray()) {
                if (text.FontSize < editor.FontSize)
                    text.FontSize = editor.FontSize;
                if (text.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue)
                    text.ClearValue(TextElement.ForegroundProperty);
                var decoration = done ? TextDecorations.Strikethrough : null;
                if (text.TextDecorations != decoration) text.TextDecorations = decoration;
            }
        }
    }
    static string PromptCategoryName(Window owner, string current) {
        var dialog = new Window {
            FontFamily = NoteFont(), FontSize = 14,
            Owner = owner, Title = "分类名称", Width = 290, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        var input = new TextBox { Text = current, MaxLength = 60, Margin = new Thickness(0, 0, 0, 10) };
        var save = new Button { Content = "保存", IsDefault = true, Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(input);
        panel.Children.Add(save);
        dialog.Content = panel;
        dialog.Loaded += (sender, args) => { input.Focus(); input.SelectAll(); };
        dialog.PreviewKeyDown += (sender, args) => {
            if (args.Key == System.Windows.Input.Key.Escape) dialog.Close();
        };
        save.Click += (sender, args) => {
            if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }
    static ControlTemplate BuildTabTemplate() {
        return (ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>
  <Border x:Name='PaperTab' Background='{TemplateBinding Background}' CornerRadius='4,0,0,4'
      Padding='{TemplateBinding Padding}' ClipToBounds='True'>
    <ContentPresenter VerticalAlignment='Center' />
  </Border>
</ControlTemplate>");
    }
    static double LinearLight(double channel) {
        return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
    }

    static System.Windows.Media.Color ReadableInk(int rgb, bool header) {
        double red = (rgb >> 16) / 255.0;
        double green = ((rgb >> 8) & 255) / 255.0;
        double blue = (rgb & 255) / 255.0;
        if (header) {
            const double overlay = 80.0 / 255;
            red = red * (1 - overlay) + (32.0 / 255) * overlay;
            green = green * (1 - overlay) + (37.0 / 255) * overlay;
            blue = blue * (1 - overlay) + (44.0 / 255) * overlay;
        }
        double luminance = 0.2126 * LinearLight(red) + 0.7152 * LinearLight(green) + 0.0722 * LinearLight(blue);
        const double darkInkLuminance = 0.009;
        double darkContrast = (luminance + 0.05) / (darkInkLuminance + 0.05);
        double lightContrast = 1.05 / (luminance + 0.05);
        return darkContrast >= lightContrast ? System.Windows.Media.Color.FromRgb(20, 24, 30) : System.Windows.Media.Colors.White;
    }

    static void ApplyDocumentTypography(FlowDocument document) {
        var textElements = new System.Collections.Generic.List<TextElement>();
        for (TextPointer point = document.ContentStart; point != null && point.CompareTo(document.ContentEnd) < 0;
            point = point.GetNextContextPosition(LogicalDirection.Forward)) {
            if (point.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart) {
                var element = point.GetAdjacentElement(LogicalDirection.Forward) as TextElement;
                if (element != null) textElements.Add(element);
            }
        }
        document.ClearValue(FlowDocument.ForegroundProperty);
        document.FontFamily = NoteFont();
        foreach (var element in textElements) {
            element.ClearValue(TextElement.ForegroundProperty);
            var run = element as Run;
            if (run != null && (run.Text == OpenTask || run.Text == DoneTask ||
                run.Text == UntypedTask || TaskTypes.Any(type => run.Text == TaskTypeLabel(type)))) continue;
            element.ClearValue(TextElement.FontFamilyProperty);
        }
    }
    sealed class SearchHit {
        public string Category;
        public string CategoryId;
        public string Text;
        public bool Completed;
        public DateTime? Planned;
        public bool Daily;
        public DateTime? StartDate;
        public Action<DateTime?, bool, bool> Reschedule;
        public bool Remind;
        public object Series;
        public Action<DateTime> SkipOccurrence;
        public Action Open;
        public Action Complete;
        public DateTime[] CompletionDates = new DateTime[0];
        public DateTime[] CompletedOccurrenceDays = new DateTime[0];
        public Action<DateTime> CompleteOccurrence;

        public SearchHit ForDay(DateTime day) {
            var instance = (SearchHit)MemberwiseClone();
            instance.Planned = day.Date + StartDate.Value.TimeOfDay;
            instance.Completed = false;
            instance.Complete = () => CompleteOccurrence(day);
            return instance;
        }

        public bool Matches(string keyword, int status) {
            return (status == 0 || Completed == (status == 2)) &&
                Text.IndexOf(keyword, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        public override string ToString() {
            return (Completed ? "已完成" : "未完成") + "  ·  " + Category + "  ·  " + Text + (Daily && Planned.HasValue ? "  ·  " + Planned.Value.ToString("M/d HH:mm") : "");
        }
    }

    static System.Windows.Media.FontFamily NoteFont() {
        var directory = new Uri(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fonts") + Path.DirectorySeparatorChar);
        return new System.Windows.Media.FontFamily(directory, "./#Noto Serif SC");
    }
    sealed class QuickCategory {
        public string Id { get; set; }
        public string Name { get; set; }
        public Func<string, Run> Add;
    }
    static Run AppendNewTask(RichTextBox editor, string text) {
        var line = new Paragraph();
        line.Inlines.Add(new Run(OpenTask) { FontFamily = new FontFamily("Segoe UI Symbol") });
        var date = NewTaskBadge(UntypedTask);
        line.Inlines.Add(date);
        line.Inlines.Add(new Run(text));
        editor.Document.Blocks.Add(line);
        return date;
    }
    static UIElement BuildOverview(SearchHit[] items, QuickCategory[] choices, string lastCategory, Action<string, string> add, Action<SearchHit> reschedule, Action reload = null) {
        var root = new DockPanel { Margin = new Thickness(13, 9, 13, 6) };
        TextElement.SetFontFamily(root, NoteFont());
        TextElement.SetFontSize(root, 16);
        var quick = new TextBox { Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 9),
            ToolTip = "输入新事项，回车保存到选中的分类" };
        System.Windows.Automation.AutomationProperties.SetName(quick, "新事项");
        var entry = new DockPanel();
        var create = new Button { Content = "记下", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 9) };
        var destination = new ComboBox {
            ItemsSource = choices, DisplayMemberPath = "Name", SelectedValuePath = "Id",
            Width = 78, Margin = new Thickness(0, 0, 6, 9), ToolTip = "新事项所属分类"
        };
        destination.SelectedValue = lastCategory;
        if (destination.SelectedIndex < 0) destination.SelectedIndex = 0;
        Action submit = () => {
            string text = quick.Text.Trim();
            var selected = destination.SelectedItem as QuickCategory;
            if (text.Length != 0 && selected != null) add(selected.Id, text);
        };
        create.Click += (sender, args) => submit();
        quick.PreviewKeyDown += (sender, args) => {
            if (args.Key != System.Windows.Input.Key.Enter) return;
            args.Handled = true;
            submit();
        };
        DockPanel.SetDock(create, Dock.Right);
        entry.Children.Add(create);
        DockPanel.SetDock(destination, Dock.Left);
        entry.Children.Add(destination);
        entry.Children.Add(quick);
        DockPanel.SetDock(entry, Dock.Top);
        root.Children.Add(entry);
        var sections = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = sections, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var today = DateTime.Today;
        Action render = null;
        render = () => {
            var open = PendingOccurrences(items, today).ToArray();
            var groups = new[] {
                open.Where(item => item.Planned.HasValue && item.Planned.Value.Date < today),
                open.Where(item => item.Planned.HasValue && item.Planned.Value.Date == today),
                open.Where(item => item.Planned.HasValue && item.Planned.Value.Date > today),
                open.Where(item => !item.Planned.HasValue)
            };
            var titles = new[] { "之前未完成", "今天", "明天及以后", "未安排" };
            for (int i = 0; i < groups.Length; i++) {
                var matches = groups[i].OrderBy(item => item.Planned.HasValue && item.Planned.Value.TimeOfDay == TimeSpan.Zero && i == 1
                    ? today.AddDays(1) : item.Planned.GetValueOrDefault()).ToArray();
                var rows = new StackPanel { Margin = new Thickness(4, 3, 0, 5) };
                var section = sections.Children.Count > i ? (Expander)sections.Children[i] : null;
                if (section == null) {
                    section = new Expander { IsExpanded = i == 1, Margin = new Thickness(0, 0, 0, 7), Foreground = Brushes.Black,
                        Background = new SolidColorBrush(Color.FromArgb(108, 255, 255, 255)), Padding = new Thickness(5) };
                    sections.Children.Add(section);
                }
                section.Header = titles[i] + "  ·  " + matches.Length;
                section.Content = rows;
                if (matches.Length == 0) rows.Children.Add(new TextBlock { Text = "暂无事项", Foreground = Brushes.DimGray });
                var grouped = new System.Collections.Generic.Dictionary<object, StackPanel>();
                foreach (var hit in matches) {
                    StackPanel destinationRows = rows;
                    if (i == 0 && hit.Daily && hit.Series != null) {
                        int count = matches.Count(other => other.Series == hit.Series);
                        if (count > 1 && !grouped.TryGetValue(hit.Series, out destinationRows)) {
                            destinationRows = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
                            grouped.Add(hit.Series, destinationRows);
                            rows.Children.Add(new Expander { Header = hit.Text + " · " + count + " 次未完成",
                                Content = destinationRows });
                        }
                        if (count == 1) destinationRows = rows;
                    }
                    var line = new DockPanel { Margin = new Thickness(0, 1, 0, 2) };
                    var checkbox = new Button { Content = "☐", Width = 24, FontSize = 17,
                        FontFamily = new FontFamily("Segoe UI Symbol"), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                        ToolTip = "标记为已完成" };
                    checkbox.IsEnabled = !hit.Daily || hit.Planned.GetValueOrDefault().Date <= today;
                    checkbox.Click += (sender, args) => { hit.Complete(); if (hit.Daily && reload != null) reload(); else { hit.Completed = true; render(); } };
                    DockPanel.SetDock(checkbox, Dock.Left);
                    line.Children.Add(checkbox);
                    string dateLabel = !hit.Planned.HasValue ? "安排" : hit.Planned.Value.Date == today
                        ? (hit.Planned.Value.TimeOfDay == TimeSpan.Zero ? "改期" : hit.Planned.Value.ToString("HH:mm"))
                        : hit.Planned.Value.ToString("M/d") + (hit.Planned.Value.TimeOfDay == TimeSpan.Zero ? "" : hit.Planned.Value.ToString(" HH:mm"));
                    if (hit.Daily) dateLabel = hit.Planned.Value.ToString(hit.Planned.Value.Date == today ? "HH:mm" : "M/d HH:mm");
                    var date = new Button { Content = dateLabel, FontSize = 12, Padding = new Thickness(5, 1, 5, 1),
                        Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "安排或改期" };
                    date.Click += (sender, args) => reschedule(hit);
                    if (i == 0 && hit.Daily && hit.SkipOccurrence != null) {
                        var skip = new MenuItem { Header = "跳过这一天" };
                        skip.Click += (sender, args) => {
                            hit.SkipOccurrence(hit.Planned.Value.Date);
                            if (reload != null) reload();
                        };
                        date.ContextMenu = new ContextMenu();
                        date.ContextMenu.Items.Add(skip);
                        date.ToolTip = "点击改期，右键可跳过这一天";
                    }
                    DockPanel.SetDock(date, Dock.Right);
                    line.Children.Add(date);
                    var taskLabel = new DockPanel();
                    var categoryLabel = new TextBlock {
                        Text = hit.Category, FontSize = 11, Foreground = Brushes.DimGray,
                        MaxWidth = 54, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(6, 0, 2, 0)
                    };
                    DockPanel.SetDock(categoryLabel, Dock.Right);
                    taskLabel.Children.Add(categoryLabel);
                    taskLabel.Children.Add(new TextBlock { Text = hit.Text, TextTrimming = TextTrimming.CharacterEllipsis });
                    var text = new Button { Content = taskLabel,
                        ToolTip = hit.Category + " · " + hit.Text, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                        HorizontalContentAlignment = HorizontalAlignment.Stretch };
                    text.Click += (sender, args) => hit.Open();
                    line.Children.Add(text);
                    destinationRows.Children.Add(line);
                }
            }
        };
        render();
        return root;
    }
    static System.Collections.Generic.IEnumerable<SearchHit> PendingOccurrences(
        System.Collections.Generic.IEnumerable<SearchHit> items, DateTime today) {
        foreach (var item in items) {
            if (!item.Daily || !item.StartDate.HasValue) {
                if (!item.Completed) yield return item;
                continue;
            }
            var start = item.StartDate.Value.Date;
            if (start > today) { yield return item.ForDay(start); continue; }
            var completed = new System.Collections.Generic.HashSet<DateTime>(item.CompletedOccurrenceDays);
            for (DateTime day = start; day <= today; day = day.AddDays(1))
                if (!completed.Contains(day)) yield return item.ForDay(day);
            if (completed.Contains(today)) yield return item.ForDay(today.AddDays(1));
        }
    }
    static SearchHit[] FocusItems(SearchHit[] items, DateTime today) {
        return items.Where(item => !item.Completed && item.Planned.HasValue && item.Planned.Value.Date == today.Date)
            .OrderBy(item => !item.Daily && item.Planned.Value.TimeOfDay == TimeSpan.Zero
                ? TimeSpan.FromDays(1) : item.Planned.Value.TimeOfDay)
            .Take(2).ToArray();
    }
    static UIElement BuildFocusView(SearchHit[] items, Action refresh) {
        var list = new StackPanel { Margin = new Thickness(12, 7, 12, 0) };
        TextElement.SetFontFamily(list, NoteFont());
        TextElement.SetFontSize(list, 16);
        var today = DateTime.Today;
        var next = FocusItems(PendingOccurrences(items, today).ToArray(), today);
        if (next.Length == 0) list.Children.Add(new TextBlock { Text = "今天暂无待办", Foreground = Brushes.DimGray });
        foreach (var hit in next) {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var check = new Button { Content = "☐", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 17,
                Width = 27, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                ToolTip = "标记为已完成", IsEnabled = !hit.Daily || hit.Planned.Value.Date <= today };
            check.Click += (sender, args) => { hit.Complete(); refresh(); };
            DockPanel.SetDock(check, Dock.Left);
            row.Children.Add(check);
            if (hit.Planned.HasValue) {
                DateTime when = hit.Planned.Value;
                var date = new TextBlock {
                    Text = when.Date == today ? (when.TimeOfDay == TimeSpan.Zero ? "今天" : when.ToString("HH:mm")) :
                        when.ToString("M/d") + (when.TimeOfDay == TimeSpan.Zero ? "" : when.ToString(" HH:mm")),
                    Foreground = Brushes.DimGray, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(7, 0, 0, 0)
                };
                DockPanel.SetDock(date, Dock.Right);
                row.Children.Add(date);
            }
            var title = new Button {
                Content = new TextBlock { Text = hit.Text, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = hit.Category + " · " + hit.Text, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 4, 0, 4)
            };
            title.Click += (sender, args) => hit.Open();
            row.Children.Add(title);
            list.Children.Add(row);
        }
        return list;
    }
    static void ShowAllTasks(Window owner, SearchHit[] items) {
        var dated = items.SelectMany(item => item.CompletionDates.Select(date =>
            new { Item = item, Date = (DateTime?)date }));
        var undated = items.Where(item => item.Completed && item.CompletionDates.Length == 0)
            .Select(item => new { Item = item, Date = (DateTime?)null });
        var entries = dated.Concat(undated).OrderByDescending(entry => entry.Date).ToArray();
        var dialog = new Window {
            Owner = owner, Title = "全部待办", Width = 435, Height = 420, MinWidth = 300, MinHeight = 220,
            FontFamily = NoteFont(), FontSize = 15, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        SearchHit chosen = null;
        Action<StackPanel, SearchHit, string> addRow = (rows, item, stamp) => {
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap });
            label.Children.Add(new TextBlock { Text = stamp == null ? item.Category : stamp + "  ·  " + item.Category,
                Foreground = Brushes.DimGray, FontSize = 12, Margin = new Thickness(0, 3, 0, 0) });
            var row = new Button { Content = label, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(5),
                Margin = new Thickness(0, 0, 0, 5) };
            row.Click += (sender, args) => { chosen = item; dialog.DialogResult = true; };
            rows.Children.Add(row);
        };
        var pendingRows = new StackPanel { Margin = new Thickness(13) };
        var today = DateTime.Today;
        var open = PendingOccurrences(items, today).ToArray();
        var groups = new[] {
            open.Where(item => item.Planned.HasValue && item.Planned.Value.Date < today),
            open.Where(item => item.Planned.HasValue && item.Planned.Value.Date == today),
            open.Where(item => item.Planned.HasValue && item.Planned.Value.Date > today),
            open.Where(item => !item.Planned.HasValue)
        };
        string[] headings = { "之前未完成", "今天", "明天及以后", "未安排" };
        for (int i = 0; i < groups.Length; i++) {
            var section = groups[i].OrderBy(item => i == 1 && !item.Daily &&
                item.Planned.Value.TimeOfDay == TimeSpan.Zero ? today.AddDays(1) : item.Planned.GetValueOrDefault()).ToArray();
            if (section.Length == 0) continue;
            pendingRows.Children.Add(new TextBlock { Text = headings[i] + "  ·  " + section.Length,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(5, 7, 0, 3) });
            foreach (var item in section) {
                string stamp = null;
                if (item.Planned.HasValue) {
                    var when = item.Planned.Value;
                    if (i == 1) stamp = item.Daily || when.TimeOfDay != TimeSpan.Zero ? when.ToString("HH:mm") : null;
                    else stamp = when.ToString(item.Daily || when.TimeOfDay != TimeSpan.Zero ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd");
                    if (item.Daily) stamp = "每日 " + stamp;
                }
                addRow(pendingRows, item, stamp);
            }
        }
        if (open.Length == 0) pendingRows.Children.Add(new TextBlock { Text = "暂无未完成事项", Foreground = Brushes.DimGray });
        var completedRows = new StackPanel { Margin = new Thickness(13) };
        if (entries.Length == 0) completedRows.Children.Add(new TextBlock { Text = "暂无已完成事项", Foreground = Brushes.DimGray });
        foreach (var entry in entries) {
            string stamp = !entry.Date.HasValue ? "完成时间未记录" : entry.Date.Value.ToString(
                entry.Date.Value.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm");
            addRow(completedRows, entry.Item, stamp);
        }
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "未完成", Content = new ScrollViewer {
            Content = pendingRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        tabs.Items.Add(new TabItem { Header = "已完成", Content = new ScrollViewer {
            Content = completedRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        tabs.SelectedIndex = 0;
        dialog.Content = tabs;
        if (dialog.ShowDialog() == true && chosen != null) chosen.Open();
    }
    static void SearchNotes(Window owner, System.Collections.Generic.IEnumerable<Func<SearchHit[]>> sources) {
        var originals = sources.SelectMany(source => source()).ToArray();
        var all = PendingOccurrences(originals, DateTime.Today).Concat(originals.Where(item => item.Completed)).ToArray();
        var dialog = new Window {
            FontFamily = NoteFont(), FontSize = 14,
            Owner = owner, Title = "搜索事项", Width = 495, Height = 410, MinWidth = 330, MinHeight = 255,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var panel = new DockPanel { Margin = new Thickness(14) };
        var filters = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var status = new ComboBox { Width = 94, Margin = new Thickness(8, 0, 0, 0), ToolTip = "完成状态" };
        foreach (string option in new[] { "全部状态", "未完成", "已完成" }) status.Items.Add(option);
        status.SelectedIndex = 0;
        DockPanel.SetDock(status, Dock.Right);
        filters.Children.Add(status);
        var keyword = new TextBox { Padding = new Thickness(5), ToolTip = "输入事项关键词" };
        System.Windows.Automation.AutomationProperties.SetName(keyword, "事项关键词");
        filters.Children.Add(keyword);
        DockPanel.SetDock(filters, Dock.Top);
        panel.Children.Add(filters);
        var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var open = new Button { Content = "打开事项", IsDefault = true, Padding = new Thickness(10, 3, 10, 3) };
        DockPanel.SetDock(open, Dock.Right);
        footer.Children.Add(open);
        var feedback = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        footer.Children.Add(feedback);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        var results = new ListBox();
        panel.Children.Add(results);
        dialog.Content = panel;
        Action refresh = () => {
            string text = keyword.Text.Trim();
            var matches = all.Where(hit => hit.Matches(text, status.SelectedIndex)).ToArray();
            results.ItemsSource = matches;
            results.SelectedIndex = matches.Length > 0 ? 0 : -1;
            feedback.Text = matches.Length == 0 ? "没有找到事项" : matches.Length + " 条事项";
        };
        SearchHit chosen = null;
        Action choose = () => {
            chosen = results.SelectedItem as SearchHit;
            if (chosen != null) dialog.DialogResult = true;
        };
        keyword.TextChanged += (sender, args) => refresh();
        status.SelectionChanged += (sender, args) => refresh();
        results.SelectionChanged += (sender, args) => open.IsEnabled = results.SelectedItem != null;
        results.MouseDoubleClick += (sender, args) => {
            if (ItemsControl.ContainerFromElement(results, args.OriginalSource as DependencyObject) != null) choose();
        };
        open.Click += (sender, args) => choose();
        dialog.PreviewKeyDown += (sender, args) => {
            if (args.Key == System.Windows.Input.Key.Escape) dialog.Close();
        };
        dialog.Loaded += (sender, args) => keyword.Focus();
        refresh();
        if (dialog.ShowDialog() == true && chosen != null) chosen.Open();
    }
    static string FormatNoteClock(DateTime now) {
        string[] weekdays = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
        return now.ToString("yyyy-MM-dd  HH:mm", CultureInfo.InvariantCulture) + "  " + weekdays[(int)now.DayOfWeek];
    }
    static double SnapOffset(double start, double end, double edgeStart, double edgeEnd, double threshold) {
        double nearStart = edgeStart - start;
        double nearEnd = edgeEnd - end;
        bool canSnapStart = Math.Abs(nearStart) <= threshold || (start < edgeStart && end > edgeStart);
        bool canSnapEnd = Math.Abs(nearEnd) <= threshold || (end > edgeEnd && start < edgeEnd);
        if (canSnapStart && canSnapEnd)
            return Math.Abs(nearStart) <= Math.Abs(nearEnd) ? nearStart : nearEnd;
        if (canSnapStart) return nearStart;
        return canSnapEnd ? nearEnd : 0;
    }

    static void SnapToScreenEdge(Window window) {
        var source = PresentationSource.FromVisual(window);
        if (source == null || source.CompositionTarget == null) return;
        var scale = source.CompositionTarget.TransformToDevice;
        var first = window.PointToScreen(new Point(0, 0));
        var last = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
        var area = Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle).WorkingArea;
        const double snapDistance = 36;
        double dx = SnapOffset(first.X, last.X, area.Left, area.Right, snapDistance * scale.M11);
        double dy = SnapOffset(first.Y, last.Y, area.Top, area.Bottom, snapDistance * scale.M22);
        if (dx != 0) window.Left += dx / scale.M11;
        if (dy != 0) window.Top += dy / scale.M22;
    }
    const double SidebarWidth = 76;
    static readonly Thickness NoteSurfaceMargin = new Thickness(0, 5, 7, 8);
    static Grid DecorateNote(ContentControl content) {
        var surface = new Grid { Margin = NoteSurfaceMargin };
        var shadow = new Border {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(74, 39, 49, 57)),
            IsHitTestVisible = false,
            Effect = new DropShadowEffect {
                Color = Color.FromRgb(24, 33, 40), BlurRadius = 13, ShadowDepth = 2, Direction = 270, Opacity = 0.34
            }
        };
        var edge = new Border {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush(Color.FromArgb(160, 255, 255, 255), Color.FromArgb(62, 92, 107, 116), 90),
            IsHitTestVisible = false
        };
        surface.Children.Add(shadow);
        surface.Children.Add(content);
        surface.Children.Add(edge);
        return surface;
    }
    static void ToggleNoteHighlight(RichTextBox editor) {
        if (editor.Selection.IsEmpty) return;
        var yellow = Color.FromRgb(255, 232, 163);
        var selected = editor.Selection.GetPropertyValue(TextElement.BackgroundProperty) as SolidColorBrush;
        editor.Selection.ApplyPropertyValue(TextElement.BackgroundProperty,
            selected != null && selected.Color == yellow ? null : new SolidColorBrush(yellow));
    }

    static ContextMenu NoteEditorMenu(RichTextBox editor) {
        var menu = new ContextMenu { FontFamily = NoteFont() };
        var bold = new MenuItem {
            Header = "加粗 / 取消加粗", Command = EditingCommands.ToggleBold,
            CommandTarget = editor, InputGestureText = "Ctrl+B"
        };
        var highlight = new MenuItem { Header = "黄底标记 / 取消标记" };
        highlight.Click += (sender, args) => ToggleNoteHighlight(editor);
        menu.Opened += (sender, args) => {
            bold.IsEnabled = !editor.Selection.IsEmpty;
            highlight.IsEnabled = !editor.Selection.IsEmpty;
        };
        menu.Items.Add(bold);
        menu.Items.Add(highlight);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "剪切", Command = System.Windows.Input.ApplicationCommands.Cut, CommandTarget = editor });
        menu.Items.Add(new MenuItem { Header = "复制", Command = System.Windows.Input.ApplicationCommands.Copy, CommandTarget = editor });
        menu.Items.Add(new MenuItem { Header = "粘贴", Command = System.Windows.Input.ApplicationCommands.Paste, CommandTarget = editor });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "全选", Command = System.Windows.Input.ApplicationCommands.SelectAll, CommandTarget = editor });
        return menu;
    }
    static string[] CategoryFiles(string primary) {
        return new[] { ".bounds", ".image", ".note", ".color", ".name", ".txt" }
            .Select(extension => Path.ChangeExtension(primary, extension)).Where(File.Exists).ToArray();
    }

    static void MoveCategoryFiles(string[] files, string target) {
        var moved = new System.Collections.Generic.List<string>();
        try {
            foreach (string file in files) {
                File.Move(file, Path.Combine(target, Path.GetFileName(file)));
                moved.Add(file);
            }
        } catch {
            foreach (string file in moved.AsEnumerable().Reverse())
                File.Move(Path.Combine(target, Path.GetFileName(file)), file);
            throw;
        }
    }

    static void RecycleCategory(string primary, string folder, string title) {
        string destination = Path.Combine(folder, "recently-deleted", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "category.label"), title);
        MoveCategoryFiles(CategoryFiles(primary), destination);
    }

    static string SelectDeletedCategory(Window owner, string folder) {
        string root = Path.Combine(folder, "recently-deleted");
        string[] candidates = Directory.Exists(root)
            ? Directory.GetDirectories(root).OrderByDescending(Directory.GetCreationTimeUtc).ToArray() : new string[0];
        var dialog = new Window {
            Owner = owner, Title = "最近删除", Width = 355, Height = 300, FontFamily = NoteFont(), FontSize = 14,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var rows = new StackPanel { Margin = new Thickness(12) };
        string chosen = null;
        foreach (string directory in candidates) {
            string primary = Directory.GetFiles(directory, "*.txt").SingleOrDefault();
            if (primary == null) continue;
            string label = Path.Combine(directory, "category.label");
            var restore = new Button {
                Content = (File.Exists(label) ? File.ReadAllText(label) : "分类") + "  ·  恢复",
                Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(6), HorizontalContentAlignment = HorizontalAlignment.Left
            };
            restore.Click += (sender, args) => { chosen = primary; dialog.DialogResult = true; };
            rows.Children.Add(restore);
        }
        if (rows.Children.Count == 0)
            rows.Children.Add(new TextBlock { Text = "最近没有删除的分类。", Foreground = Brushes.DimGray });
        dialog.Content = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return dialog.ShowDialog() == true ? chosen : null;
    }

    static string PendingRestorePath(string folder) {
        return folder + ".restore-pending";
    }

    static void ApplyPendingRestore(string folder) {
        string pending = PendingRestorePath(folder);
        if (!Directory.Exists(pending)) return;
        string prior = folder + ".before-restore-" + Guid.NewGuid().ToString("N");
        if (Directory.Exists(folder)) Directory.Move(folder, prior);
        try { Directory.Move(pending, folder); }
        catch {
            if (Directory.Exists(prior)) Directory.Move(prior, folder);
            throw;
        }
    }

    static void ExportNotes(Window owner, string folder) {
        var picker = new Microsoft.Win32.SaveFileDialog {
            Title = "备份便笺", Filter = "便笺备份 (*.zip)|*.zip",
            FileName = "桌面便笺-" + DateTime.Today.ToString("yyyyMMdd")
        };
        if (picker.ShowDialog(owner) != true) return;
        string pending = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        try {
            System.IO.Compression.ZipFile.CreateFromDirectory(folder, pending);
            using (var archive = System.IO.Compression.ZipFile.Open(pending, System.IO.Compression.ZipArchiveMode.Update))
            using (var manifest = new StreamWriter(archive.CreateEntry("desktop-notes-backup.v1").Open()))
                manifest.Write("CodexDesktopNoteBackup");
            File.Copy(pending, picker.FileName, true);
            MessageBox.Show(owner, "备份已保存。", "备份便笺");
        } catch (IOException error) { MessageBox.Show(owner, error.Message, "备份失败"); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(owner, error.Message, "备份失败"); }
        finally { try { File.Delete(pending); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    static void QueueNotesRestore(Window owner, string folder) {
        var picker = new Microsoft.Win32.OpenFileDialog { Title = "恢复便笺备份", Filter = "便笺备份 (*.zip)|*.zip" };
        if (picker.ShowDialog(owner) != true) return;
        if (MessageBox.Show(owner, "重新打开便笺后，将使用这份备份。现在的便笺会另外保留一份。继续吗？",
            "恢复备份", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        string staging = folder + ".restore-check-" + Guid.NewGuid().ToString("N");
        try {
            string pending = PendingRestorePath(folder);
            if (Directory.Exists(pending)) {
                MessageBox.Show(owner, "已有一份恢复待处理，请先退出并重新打开便笺。", "恢复备份");
                return;
            }
            using (var archive = System.IO.Compression.ZipFile.OpenRead(picker.FileName)) {
                var manifest = archive.GetEntry("desktop-notes-backup.v1");
                if (manifest == null) throw new InvalidDataException("请选择由桌面便笺导出的 ZIP 备份。");
                using (var reader = new StreamReader(manifest.Open()))
                    if (reader.ReadToEnd() != "CodexDesktopNoteBackup")
                        throw new InvalidDataException("请选择由桌面便笺导出的 ZIP 备份。");
                string root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                foreach (var entry in archive.Entries) {
                    string destination = Path.GetFullPath(Path.Combine(root, entry.FullName));
                    if (entry.FullName.Contains(":") || !destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("备份包含无法恢复的文件路径。");
                }
                System.IO.Compression.ZipFileExtensions.ExtractToDirectory(archive, staging);
            }
            File.Delete(Path.Combine(staging, "desktop-notes-backup.v1"));            Directory.Move(staging, pending);
            MessageBox.Show(owner, "备份已准备好。请退出软件，再重新打开便笺。", "恢复备份");
        } catch (InvalidDataException error) { MessageBox.Show(owner, error.Message, "恢复失败"); }
        catch (IOException error) { MessageBox.Show(owner, error.Message, "恢复失败"); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(owner, error.Message, "恢复失败"); }
        finally {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    static Window ShowTaskReminder(SearchHit item, Action complete, Action snooze) {
        var notice = new Window {
            Title = "便笺提醒", Width = 310, SizeToContent = SizeToContent.Height, Topmost = true,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false,
            FontFamily = NoteFont(), FontSize = 15, WindowStartupLocation = WindowStartupLocation.Manual
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var actions = new WrapPanel();
        var done = new Button { Content = "完成", Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 7, 0) };
        var later = new Button { Content = "10 分钟后再提醒", Padding = new Thickness(9, 4, 9, 4) };
        done.Click += (sender, args) => { complete(); notice.Close(); };
        later.Click += (sender, args) => { snooze(); notice.Close(); };
        actions.Children.Add(done);
        actions.Children.Add(later);
        panel.Children.Add(actions);
        notice.Content = panel;
        notice.Loaded += (sender, args) => {
            var area = SystemParameters.WorkArea;
            notice.Left = area.Right - notice.ActualWidth - 14;
            notice.Top = area.Bottom - notice.ActualHeight - 14;
        };
        return notice;
    }
    static void RemoveCategoryEntries(ListBox tabs, ListBoxItem tab, Forms.ToolStripMenuItem trayList,
        Forms.ToolStripItem trayEntry) {
        if (tabs.SelectedItem == tab) tabs.SelectedIndex = -1;
        tabs.Items.Remove(tab);
        trayList.DropDownItems.Remove(trayEntry);
        trayEntry.Dispose();
        trayList.Enabled = trayList.DropDownItems.Count > 0;
    }
    static Window BuildFirstRunGuide() {
        string[] titles = { "先记一条事项", "安排到今天", "打开专注模式" };
        string[] instructions = {
            "在总览输入一句话，例如「读十分钟书」。选一个分类，再点「记下」或按 Enter。",
            "「安排」窗口会自动打开。选「今天」再点保存，事项就会出现在总览的「今天」。也可以先选「未安排」。",
            "点右上角的「专注」，小窗只显示今天最靠前的两条。勾掉一条，今天的下一条会自动补上。"
        };
        var dialog = new Window {
            Title = "桌面便笺 · 使用引导", Width = 418, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, FontFamily = NoteFont(), FontSize = 15,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = new Thickness(23) };
        var progress = new TextBlock { Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 10) };
        var title = new TextBlock { FontSize = 23, FontWeight = FontWeights.SemiBold };
        var body = new TextBlock {
            TextWrapping = TextWrapping.Wrap, MinHeight = 72, Margin = new Thickness(0, 9, 0, 11)
        };
        panel.Children.Add(progress);
        panel.Children.Add(title);
        panel.Children.Add(body);
        var buttons = new DockPanel { LastChildFill = false };
        var skip = new Button { Content = "跳过", IsCancel = true, Padding = new Thickness(10, 4, 10, 4) };
        var next = new Button { IsDefault = true, Padding = new Thickness(10, 4, 10, 4) };
        var back = new Button { Content = "上一步", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(skip, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        DockPanel.SetDock(back, Dock.Right);
        buttons.Children.Add(skip);
        buttons.Children.Add(next);
        buttons.Children.Add(back);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        int step = 0;
        Action render = () => {
            progress.Text = "第 " + (step + 1) + " 步，共 " + titles.Length + " 步";
            title.Text = titles[step];
            body.Text = instructions[step];
            back.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
            next.Content = step == titles.Length - 1 ? "开始记事" : "下一步";
        };
        back.Click += (sender, args) => { step--; render(); };
        next.Click += (sender, args) => {
            if (step == titles.Length - 1) dialog.Close();
            else { step++; render(); }
        };
        render();
        return dialog;
    }
    static int Run(bool check) {
        if (check) {
            var prototype = LoadNote();
            var guide = BuildFirstRunGuide();
            var guidePanel = (StackPanel)guide.Content;
            var guideButtons = (DockPanel)guidePanel.Children[3];
            var guideNext = (Button)guideButtons.Children[1];
            guideNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            guideNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if ((string)guideNext.Content != "开始记事")
                throw new InvalidOperationException("First-run guide navigation check failed.");
            string deleteCheckFolder = Path.Combine(Path.GetFullPath("work"), "check-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(deleteCheckFolder);
            string checkPrimary = Path.Combine(deleteCheckFolder, "sample.txt");
            string checkContent = Path.ChangeExtension(checkPrimary, ".note");
            try {
                File.WriteAllText(checkPrimary, "事项");
                File.WriteAllText(checkContent, "正文");
                RecycleCategory(checkPrimary, deleteCheckFolder, "测试分类");
                string recycled = Directory.GetDirectories(Path.Combine(deleteCheckFolder, "recently-deleted")).Single();
                if (File.Exists(checkPrimary) || !File.Exists(Path.Combine(recycled, "sample.note")))
                    throw new InvalidOperationException("Recent deletion check failed.");
                MoveCategoryFiles(CategoryFiles(Path.Combine(recycled, "sample.txt")), deleteCheckFolder);
                if (File.ReadAllText(checkContent) != "正文") throw new InvalidOperationException("Category recovery check failed.");
                string staging = PendingRestorePath(deleteCheckFolder);
                Directory.CreateDirectory(staging);
                File.WriteAllText(Path.Combine(staging, "sample.txt"), "备份事项");
                ApplyPendingRestore(deleteCheckFolder);
                if (File.ReadAllText(checkPrimary) != "备份事项")
                    throw new InvalidOperationException("Backup restoration check failed.");
            } finally {
                if (Directory.Exists(deleteCheckFolder)) Directory.Delete(deleteCheckFolder, true);
                var previous = Directory.GetDirectories(Path.GetDirectoryName(deleteCheckFolder), Path.GetFileName(deleteCheckFolder) + ".before-restore-*");
                foreach (var directory in previous) Directory.Delete(directory, true);
            }
            var skipExample = NewTaskBadge(PlanCode(DateTime.Today.AddDays(-1).AddHours(19), true));
            ChangePlan(skipExample, ReadPlan(skipExample.Text), true, true);
            SkipDailyOccurrence(skipExample, DateTime.Today.AddDays(-1));
            if (!HasReminder(skipExample) || CompletionHistory(skipExample).Length != 0 ||
                !CompletionRecords(skipExample).Any(record => record.Day == DateTime.Today.AddDays(-1)))
                throw new InvalidOperationException("Skipped occurrence and reminder settings check failed.");
            DateTime scenarioDay = new DateTime(2026, 12, 4);
            var recurring = new SearchHit { Daily = true, StartDate = scenarioDay.AddDays(-1).AddHours(19) };
            if (!PendingOccurrences(new[] { recurring }, scenarioDay).Select(hit => hit.Planned.Value.Date)
                .SequenceEqual(new[] { scenarioDay.AddDays(-1), scenarioDay }))
                throw new InvalidOperationException("Missed and current daily occurrences check failed.");
            recurring.CompletedOccurrenceDays = new[] { scenarioDay };
            if (!PendingOccurrences(new[] { recurring }, scenarioDay).Select(hit => hit.Planned.Value.Date)
                .SequenceEqual(new[] { scenarioDay.AddDays(-1), scenarioDay.AddDays(1) }))
                throw new InvalidOperationException("Next daily occurrence check failed.");
            DateTime inputTime;
            if (!TryReadTime("22: 00", out inputTime) || inputTime.Hour != 22 || inputTime.Minute != 0 ||
                !TryReadTime("２２：　００", out inputTime) || inputTime.Hour != 22 ||
                TryReadTime("25:00", out inputTime))
                throw new InvalidOperationException("Custom time input check failed.");
            var newlyAdded = new RichTextBox();
            var newDate = AppendNewTask(newlyAdded, "新事项");
            var chosenDate = new DateTime(2026, 12, 3, 19, 30, 0);
            ChangePlan(newDate, chosenDate, false);
            NormalizeTasks(newlyAdded);
            if (ReadPlan(newDate.Text) != chosenDate || !NoteRange(newlyAdded).Text.Contains("新事项"))
                throw new InvalidOperationException("New task scheduling check failed.");
            var formatCheck = new RichTextBox(new FlowDocument(new Paragraph(new Run("重点事项"))));
            formatCheck.SelectAll();
            ToggleNoteHighlight(formatCheck);
            if (!(formatCheck.Selection.GetPropertyValue(TextElement.BackgroundProperty) is SolidColorBrush))
                throw new InvalidOperationException("Note highlighting check failed.");
            ToggleNoteHighlight(formatCheck);
            if (formatCheck.Selection.GetPropertyValue(TextElement.BackgroundProperty) != null)
                throw new InvalidOperationException("Note highlight clearing check failed.");
            var checkTabs = new ListBox();
            var checkTab = new ListBoxItem();
            var remaining = new ListBoxItem();
            checkTabs.Items.Add(checkTab);
            checkTabs.Items.Add(remaining);
            checkTabs.SelectedItem = checkTab;
            using (var trayList = new Forms.ToolStripMenuItem()) {
                var removed = trayList.DropDownItems.Add("删除");
                var keep = trayList.DropDownItems.Add("保留");
                RemoveCategoryEntries(checkTabs, checkTab, trayList, removed);
                if (checkTabs.Items.Count != 1 || checkTabs.Items[0] != remaining ||
                    checkTabs.SelectedItem != null || trayList.DropDownItems[0] != keep)
                    throw new InvalidOperationException("Selected category removal check failed.");
                RemoveCategoryEntries(checkTabs, remaining, trayList, keep);
                if (checkTabs.Items.Count != 0 || trayList.Enabled)
                    throw new InvalidOperationException("Last category removal check failed.");
            }
            var testContent = new ContentControl();
            var glassSurface = DecorateNote(testContent);
            if (glassSurface.Children[1] != testContent || glassSurface.Children[0].IsHitTestVisible || glassSurface.Children[2].IsHitTestVisible)
                throw new InvalidOperationException("Decorative border check failed.");
            if (SnapOffset(12, 412, 0, 1000, 20) != -12 ||
                SnapOffset(592, 992, 0, 1000, 20) != 8 ||
                SnapOffset(100, 500, 0, 1000, 20) != 0 ||
                SnapOffset(-180, 220, 0, 1000, 20) != 180 ||
                SnapOffset(830, 1230, 0, 1000, 20) != -230 ||
                SnapOffset(570, 1004, 0, 960, 20) != -44)
                throw new InvalidOperationException("Screen-edge snap check failed.");
            if (prototype.FindName("NoteClock") == null ||
                FormatNoteClock(new DateTime(2026, 11, 30, 14, 5, 0)) != "2026-11-30  14:05  周一")
                throw new InvalidOperationException("Clock display check failed.");
            var sample = new SearchHit { Text = "提交报告 Report", Completed = true };
            System.Windows.Media.GlyphTypeface glyphs;
            var face = new System.Windows.Media.Typeface(NoteFont(), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (!face.TryGetGlyphTypeface(out glyphs) ||
                !glyphs.FontUri.AbsoluteUri.EndsWith("NotoSerifSC-Regular.otf", StringComparison.OrdinalIgnoreCase) ||
                !glyphs.CharacterToGlyphMap.ContainsKey('便'))
                throw new InvalidOperationException("Bundled Noto Serif SC font check failed.");
            var plannedExample = new DateTime(2026, 12, 3, 14, 30, 0);
            if (ReadPlan(PlanCode(plannedExample)) != plannedExample)
                throw new InvalidOperationException("Plan date encoding failed.");
            var choices = new[] { new QuickCategory { Id = "inbox", Name = "收件箱" },
                new QuickCategory { Id = "work", Name = "工作" } };
            var focusDay = new DateTime(2026, 12, 3);
            var morning = new SearchHit { Text = "早上", Planned = focusDay.AddHours(9) };
            var evening = new SearchHit { Text = "晚上", Planned = focusDay.AddHours(19) };
            var focused = FocusItems(new[] { evening, sample, new SearchHit { Text = "明天", Planned = focusDay.AddDays(1) }, morning }, focusDay);
            var otherDays = new[] { new SearchHit { Planned = focusDay.AddDays(-1) }, new SearchHit(),
                new SearchHit { Planned = focusDay.AddDays(1) } };
            if (FocusItems(otherDays, focusDay).Length != 0 || !focused.SequenceEqual(new[] { morning, evening }))
                throw new InvalidOperationException("Focus task ordering check failed.");
            string destinationId = null;
            string submitted = null;
            var testOverview = (DockPanel)BuildOverview(new[] { sample }, choices, "work",
                (id, text) => { destinationId = id; submitted = text; }, delegate { });
            var quickEntry = (DockPanel)testOverview.Children[0];
            ((TextBox)quickEntry.Children[2]).Text = "交报告";
            ((Button)quickEntry.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (destinationId != "work" || submitted != "交报告")
                throw new InvalidOperationException("Overview category selection check failed.");
                        if (!sample.Matches("报告", 2) || !sample.Matches("report", 0) || sample.Matches("报告", 1))
                throw new InvalidOperationException("Search filter check failed.");
            if (ReadableInk(0xE8E1BC, false) == System.Windows.Media.Colors.White ||
                ReadableInk(0x454A52, false) != System.Windows.Media.Colors.White ||
                ReadableInk(0xE8E1BC, true) == System.Windows.Media.Colors.White)
                throw new InvalidOperationException("Automatic contrast check failed.");
            var tint = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Gray);
            var tab = new ListBoxItem { Template = BuildTabTemplate(), Background = tint, IsSelected = true };
            tab.ApplyTemplate();
            var surface = (Border)tab.Template.FindName("PaperTab", tab);
            tint.Color = System.Windows.Media.Colors.Green;
            if (!object.ReferenceEquals(surface.Background, tint))
                throw new InvalidOperationException("Category color binding check failed.");
            foreach (string name in new[] { "NoteText", "NoteColor", "SearchNotes", "AddImage", "CloseNote", "DeleteNote", "Handle", "ResizeGrip" })
                if (prototype.FindName(name) == null) throw new InvalidOperationException("Missing control: " + name);
            var test = (RichTextBox)prototype.FindName("NoteText");
            if (prototype.FontFamily.Source != NoteFont().Source || test.FontSize != 16)
                throw new InvalidOperationException("Whole note typography check failed.");
            test.Document.Blocks.Clear();
            var first = new Paragraph(new Run("第一条"));
            var second = new Paragraph(new Run("第二条"));
            test.Document.Blocks.Add(first);
            test.Document.Blocks.Add(second);
            ApplyDocumentTypography(test.Document);
            NormalizeTasks(test);
            var testBadge = TypeBadge(first.Inlines.FirstInline as Run);
            if (testBadge == null) throw new InvalidOperationException("Task classification check failed.");
            testBadge.Text = "刚输入的文字" + TaskTypeLabel(TaskTypes[0]);
            ((Run)first.Inlines.FirstInline).Text = DoneTask;
            ApplyDocumentTypography(test.Document);
            NormalizeTasks(test);
            var migratedMarker = (Run)first.Inlines.FirstInline;
            var migratedBadge = TypeBadge(migratedMarker);
            if (migratedBadge == null || migratedBadge.Text != TaskTypeLabel(TaskTypes[0]) || !NoteRange(test).Text.Contains("刚输入的文字"))
                throw new InvalidOperationException("Existing task migration failed.");
            migratedBadge.Text = WithCompletionRecords(PlanCode(plannedExample, true, plannedExample.Date), new[] { new CompletionRecord { Day = plannedExample.Date, CompletedAt = plannedExample } });
            using (var saved = new MemoryStream()) {
                NoteRange(test).Save(saved, DataFormats.XamlPackage);
                saved.Position = 0;
                var restored = new RichTextBox();
                NoteRange(restored).Load(saved, DataFormats.XamlPackage);
                NormalizeTasks(restored);
                var restoredLine = (Paragraph)restored.Document.Blocks.FirstBlock;
                var restoredBadge = TypeBadge(restoredLine.Inlines.FirstInline as Run);
                if (restoredBadge == null || restoredBadge.FontSize != HiddenMetadataFontSize ||
                    restoredBadge.Foreground != Brushes.Transparent || restoredLine.Inlines.LastInline.FontSize < restored.FontSize ||
                    ReadPlan(restoredBadge.Text) != plannedExample || !IsDaily(restoredBadge) || DailyCompletion(restoredBadge) != plannedExample.Date || !CompletionHistory(restoredBadge).Contains(plannedExample))
                    throw new InvalidOperationException("Saved task date check failed.");
            }
            DateTime todayPractice = DateTime.Today.AddHours(19).AddMinutes(30);
            migratedBadge.Text = PlanCode(todayPractice, true, DateTime.Today.AddDays(-1));
            NormalizeTasks(test);
            if (migratedMarker.Text != OpenTask) throw new InvalidOperationException("Daily task reset check failed.");
            FinishTask(test, migratedMarker, migratedBadge, true);
            NormalizeTasks(test);
            if (migratedMarker.Text != DoneTask || DailyCompletion(migratedBadge) != DateTime.Today || CompletionHistory(migratedBadge).Length != 2)
                throw new InvalidOperationException("Daily task completion check failed.");
            var overduePractice = DateTime.Today.AddDays(-1).AddHours(19);
            migratedBadge.Text = PlanCode(overduePractice, true);
            FinishTask(test, migratedMarker, migratedBadge, true, overduePractice.Date);
            NormalizeTasks(test);
            if (migratedMarker.Text != OpenTask || !CompletionRecords(migratedBadge).Any(
                record => record.Day == overduePractice.Date && record.CompletedAt.Date == DateTime.Today))
                throw new InvalidOperationException("Overdue daily completion affected today's occurrence.");
            FinishTask(test, migratedMarker, migratedBadge, true);
            NormalizeTasks(test);
                        migratedBadge.Text = PlanCode(plannedExample);
            if (first.Inlines.LastInline.TextDecorations.Count == 0 ||
                (second.Inlines.LastInline.TextDecorations != null && second.Inlines.LastInline.TextDecorations.Count != 0))
                throw new InvalidOperationException("Checklist toggle check failed.");
                        SeparateCompletedTasks(test.Document);
            if (test.Document.Blocks.FirstBlock != second || test.Document.Blocks.LastBlock != first || first.Margin.Top != CompletedTaskGap || second.Margin.Bottom != 7)
                throw new InvalidOperationException("Completed task ordering check failed.");
            ((Run)first.Inlines.FirstInline).Text = OpenTask;
            SeparateCompletedTasks(test.Document);
            if (first.Margin.Top != 0)
                throw new InvalidOperationException("Completed task spacing reset failed.");
            var empty = new Paragraph(new Run(OpenTask));
            test.Document.Blocks.Add(empty);
            NormalizeTasks(test);
            test.CaretPosition = empty.ContentEnd;
            if (!HandleTaskBackspace(test) || test.Document.Blocks.Contains(empty))
                throw new InvalidOperationException("Empty checklist item removal failed.");
                        return 0;
        }
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexDesktopNote");
        ApplyPendingRestore(folder);
        Directory.CreateDirectory(folder);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using (var tray = new Forms.NotifyIcon())
        using (var menu = new Forms.ContextMenuStrip()) {
            var create = menu.Items.Add("新建便笺");
            var list = new Forms.ToolStripMenuItem("便笺列表");
            menu.Items.Add(list);
            menu.Items.Add("退出便笺软件").Click += (s, e) => app.Shutdown();
            bool exiting = false;
            app.Exit += (s, e) => { exiting = true; tray.Visible = false; };
            var host = LoadNote();
            host.Title = "桌面便笺";
            host.MinWidth = 400;
            var clock = new TextBlock { Text = FormatNoteClock(DateTime.Now) };
            var clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            var day = DateTime.Today;
            clockTimer.Tick += (sender, args) => clock.Text = FormatNoteClock(DateTime.Now);
            clockTimer.Start();
            app.Exit += (sender, args) => clockTimer.Stop();
            Action<Window> bindClock = view => {
                var label = (TextBlock)view.FindName("NoteClock");
                label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text") { Source = clock });
            };
            host.Width = 440;
            string sharedBounds = Path.Combine(folder, "workspace.bounds");
            RestoreBounds(host, sharedBounds);
            KeepVisibleOnDesktop(host);
            host.Closing += (sender, args) => {
                if (exiting || app.Dispatcher.HasShutdownStarted) return;
                args.Cancel = true;
                host.Hide();
            };
            var frame = new DockPanel();
            var sidebar = new DockPanel { Width = SidebarWidth, Margin = new Thickness(0, 12, 0, 8) };
            DockPanel.SetDock(sidebar, Dock.Left);
            frame.Children.Add(sidebar);
            var addCategory = new Button { Content = "+", ToolTip = "新建分类", Height = 25, Width = 21, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 3, 0, 0), Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(175, 55, 61, 69)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0) };
            Action sizeAddTab = () => addCategory.Width = addCategory.IsMouseOver || addCategory.IsKeyboardFocused ? 46 : 21;
            addCategory.MouseEnter += (sender, args) => sizeAddTab();
            addCategory.MouseLeave += (sender, args) => sizeAddTab();
            addCategory.IsKeyboardFocusedChanged += (sender, args) => sizeAddTab();
            DockPanel.SetDock(addCategory, Dock.Bottom);
            sidebar.Children.Add(addCategory);
                        var categories = new ListBox { Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
            var tabTemplate = BuildTabTemplate();
            categories.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            categories.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            sidebar.Children.Add(categories);
            var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            frame.Children.Add(DecorateNote(content));
            host.Background = System.Windows.Media.Brushes.Transparent;
            host.Content = frame;
            Action showHost = () => {
                host.Show();
                if (host.WindowState == WindowState.Minimized) host.WindowState = WindowState.Normal;
                host.Activate();
            };
            var searchSources = new System.Collections.Generic.List<Func<SearchHit[]>>();
            Action showRecentlyDeleted = null;
            Action undoCompletion = null;
            var undoDisplay = new Button { Visibility = Visibility.Collapsed };
            var undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            undoTimer.Tick += (sender, args) => {
                undoTimer.Stop();
                undoCompletion = null;
                undoDisplay.Visibility = Visibility.Collapsed;
            };
            Action openGuide = () => {
                var dialog = BuildFirstRunGuide();
                dialog.Owner = host;
                dialog.ShowDialog();
            };
            Func<Grid, StackPanel> addAllTasksLink = pane => {
                var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                var link = new Button {
                    Content = "全部待办", ToolTip = "查看未完成和已完成事项", FontSize = 10,
                    Foreground = Brushes.DimGray, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(4, 0, 4, 0)
                };
                link.Click += (sender, args) => ShowAllTasks(host, searchSources.SelectMany(source => source()).ToArray());
                var recentLink = new Button {
                    Content = "最近删除", ToolTip = "恢复已删除的分类", FontSize = 10, Foreground = Brushes.DimGray,
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 0, 4, 0)
                };
                recentLink.Click += (sender, args) => showRecentlyDeleted();
                var undoLink = new Button { Content = "撤销", ToolTip = "撤销刚才的完成", FontSize = 10, Foreground = Brushes.DimGray,
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 0, 4, 0) };
                undoLink.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = undoDisplay });
                undoLink.Click += (sender, args) => {
                    var undo = undoCompletion;
                    undoTimer.Stop();
                    undoCompletion = null;
                    undoDisplay.Visibility = Visibility.Collapsed;
                    if (undo != null) undo();
                };
                footer.Children.Add(link);
                footer.Children.Add(recentLink);
                footer.Children.Add(undoLink);
                var guideLink = new Button { Content = "使用引导", FontSize = 10, Foreground = Brushes.DimGray,
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 0, 4, 0) };
                guideLink.Click += (sender, args) => openGuide();
                footer.Children.Add(guideLink);
                Grid.SetRow(footer, 2);
                pane.Children.Add(footer);
                return footer;
            };
                        double defaultHomeWidth = 290 + SidebarWidth + NoteSurfaceMargin.Left + NoteSurfaceMargin.Right;
            double defaultHomeHeight = 384 + NoteSurfaceMargin.Top + NoteSurfaceMargin.Bottom;
            double categoryWidth = host.Width;
            double categoryHeight = host.Height;
            bool onOverview = false;
                            Action saveBounds = () => {
                if (!onOverview) {
                    categoryWidth = host.Width;
                    categoryHeight = host.Height;
                }
                string pending = sharedBounds + ".tmp";
                try {
                    File.WriteAllText(pending, string.Format(CultureInfo.InvariantCulture,
                        "{0:R}|{1:R}|{2:R}|{3:R}", host.Left, host.Top, categoryWidth, categoryHeight));
                    if (File.Exists(sharedBounds)) File.Replace(pending, sharedBounds, null);
                    else File.Move(pending, sharedBounds);
                } catch (IOException error) { MessageBox.Show(host, error.Message, "保存便笺位置失败"); }
                catch (UnauthorizedAccessException error) { MessageBox.Show(host, error.Message, "保存便笺位置失败"); }
            };
                Action<Thumb> wireGrip = grip => {
                grip.DragDelta += (sender, args) => {
                    host.Width = Math.Min(SystemParameters.VirtualScreenWidth, Math.Max(host.MinWidth, host.ActualWidth + args.HorizontalChange));
                    host.Height = Math.Min(SystemParameters.VirtualScreenHeight, Math.Max(host.MinHeight, host.ActualHeight + args.VerticalChange));
                };
                grip.DragCompleted += (sender, args) => saveBounds();
            };
            var homeView = LoadNote();
            bindClock(homeView);
            var home = (Grid)homeView.Content;
            var homeAllTasksLink = addAllTasksLink(home);
            const int initialOverviewColor = 0xF1F2F1;
            string overviewColorPath = Path.Combine(folder, "overview.color");
            int overviewColor = initialOverviewColor;
            try {
                int storedColor;
                if (File.Exists(overviewColorPath) && int.TryParse(File.ReadAllText(overviewColorPath), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out storedColor) && storedColor >= 0 && storedColor <= 0xFFFFFF)
                    overviewColor = storedColor == 0xCAD8D0 ? initialOverviewColor : storedColor;
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var overviewTint = new System.Windows.Media.SolidColorBrush();
            home.Background = overviewTint;
            Action updateOverviewColor = () => {
                byte red = (byte)(overviewColor >> 16);
                byte green = (byte)(overviewColor >> 8);
                byte blue = (byte)overviewColor;
                if (ReadableInk(overviewColor, false) == System.Windows.Media.Colors.White) {
                    red = (byte)((red + 255) / 2);
                    green = (byte)((green + 255) / 2);
                    blue = (byte)((blue + 255) / 2);
                }
                overviewTint.Color = System.Windows.Media.Color.FromArgb(216, red, green, blue);
            };
            updateOverviewColor();
            Action<int> saveOverviewColor = selected => {
                try {
                    string pendingColor = overviewColorPath + ".tmp";
                    File.WriteAllText(pendingColor, selected.ToString("X6", CultureInfo.InvariantCulture));
                    if (File.Exists(overviewColorPath)) File.Replace(pendingColor, overviewColorPath, null);
                    else File.Move(pendingColor, overviewColorPath);
                    overviewColor = selected;
                    updateOverviewColor();
                } catch (IOException error) { MessageBox.Show(host, error.Message, "保存总览颜色失败"); }
                catch (UnauthorizedAccessException error) { MessageBox.Show(host, error.Message, "保存总览颜色失败"); }
            };
            var overviewHeader = (DockPanel)homeView.FindName("Handle");
            overviewHeader.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(60, 255, 255, 255));
            foreach (UIElement child in overviewHeader.Children) {
                var button = child as Button;
                if (button != null) button.Foreground = System.Windows.Media.Brushes.Black;
            }
            ((TextBlock)homeView.FindName("NoteClock")).Foreground = System.Windows.Media.Brushes.Black;
            var overviewColorButton = (Button)homeView.FindName("NoteColor");
            overviewColorButton.ToolTip = "便笺配色";
            var colorMenu = new ContextMenu { PlacementTarget = overviewColorButton };
            var colorChoices = new MenuItem { Header = "自选颜色" };
            var palette = new[] {
                Tuple.Create("雾蓝", 0xCDD9E2),
                Tuple.Create("鼠尾草绿", 0xD4DDD0),
                Tuple.Create("燕麦米", 0xE7DECF),
                Tuple.Create("灰粉", 0xE4D4D7),
                Tuple.Create("烟紫", 0xDCD6E5)
            };
            foreach (var option in palette) {
                int choice = option.Item2;
                var swatch = new Border {
                    Width = 14, Height = 14, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1),
                    BorderBrush = Brushes.Silver,
                    Background = new SolidColorBrush(Color.FromRgb((byte)(choice >> 16), (byte)(choice >> 8), (byte)choice))
                };
                var preset = new MenuItem { Header = option.Item1, Icon = swatch };
                preset.Click += (sender, args) => saveOverviewColor(choice);
                colorChoices.Items.Add(preset);
            }
            colorChoices.Items.Add(new Separator());
            var custom = new MenuItem { Header = "自定义颜色…" };
            custom.Click += (sender, args) => {
                using (var picker = new Forms.ColorDialog {
                    FullOpen = true, Color = System.Drawing.Color.FromArgb(unchecked((int)0xFF000000) | overviewColor)
                }) {
                    if (picker.ShowDialog() == Forms.DialogResult.OK) saveOverviewColor(picker.Color.ToArgb() & 0xFFFFFF);
                }
            };
            var reset = new MenuItem { Header = "恢复初始颜色" };
            reset.Click += (sender, args) => saveOverviewColor(initialOverviewColor);
            colorChoices.Items.Add(custom);
            colorMenu.Items.Add(colorChoices);
            colorMenu.Items.Add(reset);
            overviewColorButton.ContextMenu = colorMenu;
            overviewColorButton.Click += (sender, args) => colorMenu.IsOpen = true;
            var homeClip = new System.Windows.Media.RectangleGeometry { RadiusX = 12, RadiusY = 12 };
            home.Clip = homeClip;
            home.SizeChanged += (sender, args) => homeClip.Rect = new Rect(new Point(0, 0), args.NewSize);
            foreach (string name in new[] { "NoteText", "DeleteNote" })
                ((UIElement)homeView.FindName(name)).Visibility = Visibility.Collapsed;
            ((Button)homeView.FindName("CloseNote")).Click += (sender, args) => host.Hide();
            var overviewSearch = (Button)homeView.FindName("SearchNotes");
            overviewSearch.Click += (sender, args) => SearchNotes(host, searchSources);
            var focusButton = (Button)homeView.FindName("AddImage");
            focusButton.Width = 55;
            var overviewGrip = (Thumb)homeView.FindName("ResizeGrip");
            bool focusMode = false;
            Action applyFocusMode = () => {
                var showFull = focusMode ? Visibility.Collapsed : Visibility.Visible;
                sidebar.Visibility = showFull;
                overviewSearch.Visibility = showFull;
                overviewColorButton.Visibility = showFull;
                overviewGrip.Visibility = showFull;
                homeAllTasksLink.Visibility = showFull;
                string label = focusMode ? "回总览" : "专注";
                focusButton.Content = label;
                focusButton.ToolTip = label;
                System.Windows.Automation.AutomationProperties.SetName(focusButton, label);
                host.MinWidth = focusMode ? 280 : onOverview ? defaultHomeWidth : 400;
            };
            applyFocusMode();
            ((DockPanel)homeView.FindName("Handle")).MouseLeftButtonDown += (sender, args) => { host.DragMove(); SnapToScreenEdge(host); saveBounds(); };
            wireGrip((Thumb)homeView.FindName("ResizeGrip"));
            var homeBody = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            Grid.SetRow(homeBody, 1);
            home.Children.Add(homeBody);
            homeView.Content = null;
            var quickCategories = new System.Collections.Generic.List<QuickCategory>();
            string preferencePath = Path.Combine(folder, "quick-category.pref");
            string lastCategory = null;
            try { if (File.Exists(preferencePath)) lastCategory = File.ReadAllText(preferencePath).Trim(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Func<string, Action> attach = null;
            string inbox = Path.Combine(folder, "inbox.txt");
            string overviewCategory = null;
            bool openingCategoryEditor = false;
            Action refreshOverview = null;
            refreshOverview = () => {
                if (focusMode) {
                    homeBody.Content = BuildFocusView(searchSources.SelectMany(source => source()).ToArray(), refreshOverview);
                    return;
                }
                string inboxId = Path.GetFileName(inbox);
                var choices = quickCategories.ToList();
                if (!choices.Any(option => option.Id == inboxId))
                    choices.Insert(0, new QuickCategory { Id = inboxId, Name = "收件箱" });
                var items = searchSources.SelectMany(source => source())
                    .Where(item => overviewCategory == null || item.CategoryId == overviewCategory).ToArray();
                homeBody.Content = BuildOverview(items, choices.ToArray(),
                    overviewCategory ?? lastCategory ?? inboxId, (id, text) => {
                    try {
                        var target = quickCategories.FirstOrDefault(option => option.Id == id);
                        if (target == null && id == inboxId) {
                            if (!File.Exists(inbox)) File.WriteAllText(inbox, "");
                            attach(inbox);
                            target = quickCategories.First(option => option.Id == inboxId);
                        }
                        if (target == null) return;
                        Run newTaskDate = target.Add(text);
                        lastCategory = id;
                        try { File.WriteAllText(preferencePath, id); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        PickPlan(host, null, false, (value, daily, remind) => ChangePlan(newTaskDate, value, daily, remind));
                        refreshOverview();
                    } catch (IOException error) { MessageBox.Show(host, error.Message, "新事项保存失败"); }
                    catch (UnauthorizedAccessException error) { MessageBox.Show(host, error.Message, "新事项保存失败"); }
                                }, hit => PickPlan(host, hit.StartDate, hit.Daily, (value, daily, remind) => {
                    hit.Reschedule(value, daily, remind);
                    refreshOverview();
                }, hit.Remind), refreshOverview);
            };
            Action<RichTextBox, Run, Run, DateTime?> completeWithUndo = (editor, marker, badge, occurrence) => {
                var undoDay = occurrence.GetValueOrDefault(DateTime.Today);
                if (IsDaily(badge) && (undoDay.Date > DateTime.Today || undoDay.Date < ReadPlan(badge.Text).Value.Date)) return;
                FinishTask(editor, marker, badge, true, occurrence);
                undoCompletion = () => {
                    if (marker.Parent == null || (badge != null && badge.Parent == null)) return;
                    FinishTask(editor, marker, badge, false, undoDay);
                    if (onOverview) refreshOverview();
                };
                undoDisplay.Visibility = Visibility.Visible;
                undoTimer.Stop();
                undoTimer.Start();
            };
            Action<string> showFilteredOverview = id => {
                overviewCategory = id;
                onOverview = true;
                applyFocusMode();
                host.Width = Math.Min(focusMode ? 320 : defaultHomeWidth, SystemParameters.VirtualScreenWidth);
                host.Height = Math.Min(focusMode ? 148 : defaultHomeHeight, SystemParameters.VirtualScreenHeight);
                if (host.IsLoaded) {
                    host.Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(host.Left,
                        SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - host.Width));
                    host.Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(host.Top,
                        SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - host.Height));
                }
                refreshOverview();
                content.Content = home;
                showHost();
            };
            focusButton.Click += (sender, args) => {
                focusMode = !focusMode;
                applyFocusMode();
                showFilteredOverview(overviewCategory);
            };
            Action showOverview = () => {
                focusMode = false;
                applyFocusMode();
                categories.SelectedIndex = -1;
                showFilteredOverview(null);
            };
            var dailyEditors = new System.Collections.Generic.List<RichTextBox>();
            string reminderLog = Path.Combine(folder, "reminders.log");
            var reminderState = new System.Collections.Generic.Dictionary<string, DateTime>();
            try {
                if (File.Exists(reminderLog)) foreach (string line in File.ReadLines(reminderLog)) {
                    string[] fields = line.Split('|');
                    long ticks;
                    if (fields.Length == 2 && long.TryParse(fields[1], out ticks) &&
                        ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks)
                        reminderState[fields[0]] = new DateTime(ticks);
                }
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Action recordReminderState = () => {
                try {
                    File.WriteAllLines(reminderLog, reminderState.Select(entry => entry.Key + "|" + entry.Value.Ticks));
                } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            };            Window activeReminder = null;
            var reminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            reminderTimer.Tick += (sender, args) => {
                if (activeReminder != null) return;
                DateTime now = DateTime.Now;
                foreach (var item in PendingOccurrences(searchSources.SelectMany(source => source()), now.Date)
                    .Where(hit => hit.Remind && hit.Planned.HasValue && hit.Planned.Value.Date == now.Date && hit.Planned.Value <= now)
                    .OrderBy(hit => hit.Planned)) {
                    string identity = item.CategoryId + "\n" + item.Text + "\n" + item.Planned.Value.ToString("yyyyMMddHHmm");
                    string key;
                    using (var hash = System.Security.Cryptography.SHA256.Create())
                        key = Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(identity)));
                    DateTime deferred;
                    if (reminderState.TryGetValue(key, out deferred) && (deferred == DateTime.MaxValue || deferred > now)) continue;
                    reminderState[key] = DateTime.MaxValue;
                    recordReminderState();
                    activeReminder = ShowTaskReminder(item, () => {
                        item.Complete();
                        if (onOverview) refreshOverview();
                    }, () => {
                        reminderState[key] = DateTime.Now.AddMinutes(10);
                        recordReminderState();
                    });
                                        activeReminder.Closed += (source, closed) => activeReminder = null;
                    activeReminder.Show();
                    break;
                }
            };
            reminderTimer.Start();
            app.Exit += (sender, args) => reminderTimer.Stop();
            clockTimer.Tick += (sender, args) => {
                if (day == DateTime.Today) return;
                day = DateTime.Today;
                foreach (var editor in dailyEditors.ToArray()) {
                    editor.BeginChange();
                    try { NormalizeTasks(editor); SeparateCompletedTasks(editor.Document); }
                    finally { editor.EndChange(); }
                }
                if (onOverview) refreshOverview();
            };
            var homeTab = new Button {
                Content = "全部", ToolTip = "查看所有分类的待办", Height = 24, Width = 39, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, 5), Foreground = System.Windows.Media.Brushes.White, FontSize = 11,
                BorderThickness = new Thickness(0), Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(0x99, 0x45, 0x4A, 0x52))
            };
            DockPanel.SetDock(homeTab, Dock.Top);
            sidebar.Children.Insert(0, homeTab);
            homeTab.Click += (sender, args) => showOverview();

            int count = 0;
            attach = path => {
                var note = LoadNote();
                bindClock(note);
                var pane = (Grid)note.Content;
                addAllTasksLink(pane);
                const double cornerRadius = 12;
                var outline = new System.Windows.Media.RectangleGeometry { RadiusX = cornerRadius, RadiusY = cornerRadius };
                pane.Clip = outline;
                pane.SizeChanged += (sender, args) => outline.Rect = new Rect(new Point(0, 0), args.NewSize);



                pane.Background = overviewTint;
                var bodyInk = Brushes.Black;
                var editor = (RichTextBox)note.FindName("NoteText");
                editor.Foreground = bodyInk;
                editor.CaretBrush = bodyInk;
                editor.ContextMenu = NoteEditorMenu(editor);
                var header = (DockPanel)note.FindName("Handle");
                header.Background = overviewHeader.Background;
                foreach (UIElement child in header.Children) {
                    var button = child as Button;
                    if (button != null) button.Foreground = bodyInk;
                    var label = child as TextBlock;
                    if (label != null) label.Foreground = bodyInk;
                }
                ((Button)note.FindName("NoteColor")).Visibility = Visibility.Collapsed;
                                string imagePath = Path.ChangeExtension(path, ".image");
                string richPath = Path.ChangeExtension(path, ".note");
                if (File.Exists(richPath)) {
                    using (var saved = File.OpenRead(richPath)) NoteRange(editor).Load(saved, DataFormats.XamlPackage);
                } else {
                    editor.Document.Blocks.Clear();
                    foreach (string line in File.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                        editor.Document.Blocks.Add(new Paragraph(new Run(line)));
                    if (File.Exists(imagePath)) {
                        try { editor.Document.Blocks.Add(PictureLine(DecodeImage(File.ReadAllBytes(imagePath)))); }
                        catch (Exception error) {
                            MessageBox.Show("这张便笺的图片无法读取。\n" + error.Message, "桌面便笺");
                        }
                    }
                }
                ApplyDocumentTypography(editor.Document);
                editor.Document.Foreground = bodyInk;
                editor.Document.FontSize = editor.FontSize;
                ((Button)note.FindName("AddImage")).Click += (sender, args) => {
                    TextPointer caret = editor.CaretPosition;
                    var picker = new Microsoft.Win32.OpenFileDialog {
                        Title = "为这张便笺选择图片",
                        Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff"
                    };
                    if (picker.ShowDialog(host) != true) return;
                    try {
                        var bitmap = DecodeImage(File.ReadAllBytes(picker.FileName));
                        editor.BeginChange();
                        try { InsertPicture(editor, caret, bitmap); }
                        finally { editor.EndChange(); }
                        editor.Focus();
                    } catch (Exception error) {
                        MessageBox.Show(host, error.Message, "添加图片失败");
                    }
                };
                wireGrip((Thumb)note.FindName("ResizeGrip"));
                NormalizeTasks(editor);
                SeparateCompletedTasks(editor.Document);
                Func<Point, Run> taskMarkerAt = point => {
                    TextPointer hit = editor.GetPositionFromPoint(point, false);
                    if (hit == null || hit.Paragraph == null) return null;
                    var marker = hit.Paragraph.Inlines.FirstInline as Run;
                    if (marker == null || (marker.Text != OpenTask && marker.Text != DoneTask)) return null;
                    return hit.CompareTo(marker.ContentEnd) <= 0 ? marker : null;
                };
                editor.AddHandler(System.Windows.Input.Mouse.QueryCursorEvent, new System.Windows.Input.QueryCursorEventHandler((sender, args) => {
                    if (taskMarkerAt(args.GetPosition(editor)) == null) return;
                    args.Cursor = System.Windows.Input.Cursors.Arrow;
                    args.Handled = true;
                }), true);
                editor.PreviewMouseLeftButtonDown += (sender, args) => {
                    Run marker = taskMarkerAt(args.GetPosition(editor));
                    if (marker == null) return;
                    args.Handled = true;
                    var badge = TypeBadge(marker);
                    if (marker.Text == OpenTask) completeWithUndo(editor, marker, badge, null);
                    else FinishTask(editor, marker, badge, false);
                };
                editor.PreviewMouseRightButtonUp += (sender, args) => {
                    var badge = TypeBadge(taskMarkerAt(args.GetPosition(editor)));
                    if (badge == null) return;
                    args.Handled = true;
                    PickPlan(host, ReadPlan(badge.Text), IsDaily(badge), (value, daily, remind) => ChangePlan(badge, value, daily, remind), HasReminder(badge));
                };
                                editor.PreviewKeyDown += (sender, args) => {
                    if (args.Key == System.Windows.Input.Key.Back &&
                        System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None) {
                        args.Handled = HandleTaskBackspace(editor);
                        return;
                    }
                    if (args.Key != System.Windows.Input.Key.Enter ||
                        System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
                    args.Handled = true;
                    editor.BeginChange();
                    try {
                        if (!editor.Selection.IsEmpty) editor.Selection.Text = "";
                        var caret = editor.CaretPosition;
                        var current = caret.Paragraph;
                        var currentMarker = current == null ? null : current.Inlines.FirstInline as Run;
                        if (currentMarker != null && (currentMarker.Text == OpenTask || currentMarker.Text == DoneTask) &&
                            caret.CompareTo(currentMarker.ContentEnd) < 0)
                            caret = currentMarker.ContentEnd;
                        var currentBadge = TypeBadge(currentMarker);
                        if (currentBadge != null && caret.CompareTo(currentBadge.ContentEnd) < 0)
                            caret = currentBadge.ContentEnd;
                        var next = caret.InsertParagraphBreak().Paragraph;
                        if (next != null) {
                            var marker = new Run(OpenTask) { FontFamily = new System.Windows.Media.FontFamily("Segoe UI Symbol") };
                            if (next.Inlines.FirstInline == null) next.Inlines.Add(marker);
                            else next.Inlines.InsertBefore(next.Inlines.FirstInline, marker);
                            var nextBadge = NewTaskBadge(UntypedTask);
                            next.Inlines.InsertAfter(marker, nextBadge);
                            editor.CaretPosition = nextBadge.ElementEnd;
                        }
                    } finally { editor.EndChange(); }
                };
                bool isInbox = string.Equals(path, inbox, StringComparison.OrdinalIgnoreCase);
                string title = isInbox ? "收件箱" : "便笺 " + (++count);
                string namePath = Path.ChangeExtension(path, ".name");
                if (File.Exists(namePath)) {
                    try {
                        string stored = File.ReadAllText(namePath).Trim();
                        if (stored.Length > 0) title = stored;
                    } catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                var quickCategory = new QuickCategory {
                    Id = Path.GetFileName(path), Name = title,
                    Add = text => AppendNewTask(editor, text)
                };
                quickCategories.Add(quickCategory);
                note.Title = title;
                var entry = list.DropDownItems.Add(title);
                Action updateLabel = () => {
                    string preview = NoteRange(editor).Text.Replace(OpenTask, "").Replace(DoneTask, "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (preview.Length > 24) preview = preview.Substring(0, 24) + "…";
                    entry.Text = preview.Length == 0 ? title : title + " · " + preview;
                };
                updateLabel();
                var tabLabel = new TextBlock {
                    Text = title, TextTrimming = TextTrimming.None,
                    Foreground = bodyInk, FontSize = 13, VerticalAlignment = VerticalAlignment.Center
                };
                var category = new ListBoxItem {
                    Content = tabLabel, ToolTip = title, Padding = new Thickness(4, 0, 2, 0),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(36, 0, 0, 3), Height = 29, Template = tabTemplate,
                    Background = overviewTint
                };
                Action rename = () => {
                    string name = PromptCategoryName(host, title);
                    if (name == null || name == title) return;
                    try {
                        string pendingName = namePath + ".tmp";
                        File.WriteAllText(pendingName, name);
                        if (File.Exists(namePath)) File.Replace(pendingName, namePath, null);
                        else File.Move(pendingName, namePath);
                        title = name;
                        quickCategory.Name = name;
                        tabLabel.Text = name;
                        category.ToolTip = name;
                        updateLabel();
                    } catch (IOException error) { MessageBox.Show(host, error.Message, "保存分类名称失败"); }
                    catch (UnauthorizedAccessException error) { MessageBox.Show(host, error.Message, "保存分类名称失败"); }
                };
                var renameItem = new MenuItem { Header = "重命名" };
                renameItem.Click += (sender, args) => rename();
                category.ContextMenu = new ContextMenu();
                category.ContextMenu.Items.Add(renameItem);
                category.MouseDoubleClick += (sender, args) => {
                    if (args.ChangedButton != System.Windows.Input.MouseButton.Left) return;
                    args.Handled = true;
                    rename();
                };
                category.Selected += (sender, args) => category.Margin = new Thickness(0, 0, 0, 3);
                category.Unselected += (sender, args) => category.Margin = new Thickness(36, 0, 0, 3);
                categories.Items.Add(category);

                category.Selected += (sender, args) => {
                    if (!openingCategoryEditor) showFilteredOverview(quickCategory.Id);
                };
                Action show = () => {
                    if (onOverview) {
                        focusMode = false;
                        onOverview = false;
                        applyFocusMode();
                        host.Width = categoryWidth;
                        host.Height = categoryHeight;
                    }
                    openingCategoryEditor = true;
                    try { categories.SelectedItem = category; }
                    finally { openingCategoryEditor = false; }
                    content.Content = pane;
                    showHost();
                };
                category.PreviewMouseLeftButtonDown += (sender, args) => {
                    if (!onOverview && category.IsSelected && args.ClickCount == 1)
                        showFilteredOverview(quickCategory.Id);
                };
                var openCategory = new MenuItem { Header = "打开分类正文" };
                openCategory.Click += (sender, args) => show();
                category.ContextMenu.Items.Insert(0, openCategory);
                                Func<SearchHit[]> searchSource = () => editor.Document.Blocks.OfType<Paragraph>().Select(line => {
                    var marker = line.Inlines.FirstInline as Run;
                    if (marker == null || (marker.Text != OpenTask && marker.Text != DoneTask)) return null;
                    Run badge = TypeBadge(marker);
                    TextPointer bodyStart = badge == null ? marker.ElementEnd : badge.ElementEnd;
                    string text = new TextRange(bodyStart, line.ContentEnd).Text.Trim();
                    if (text.Length == 0) return null;
                    var startDate = badge == null ? null : ReadPlan(badge.Text);
                    bool daily = IsDaily(badge);
                    var visibleDate = daily && startDate.Value.Date < DateTime.Today
                        ? DateTime.Today + startDate.Value.TimeOfDay : startDate;
                    return new SearchHit {
                        Category = title, CategoryId = quickCategory.Id, Text = text,
                        Completed = daily ? CompletionRecords(badge).Any(record => record.Day == DateTime.Today && record.CompletedAt != DateTime.MinValue) && startDate.Value.Date <= DateTime.Today : marker.Text == DoneTask,
                        Planned = visibleDate, StartDate = startDate, Daily = daily,
                        CompletionDates = CompletionHistory(badge),
                        CompletedOccurrenceDays = CompletionRecords(badge).Select(record => record.Day).ToArray(),
                        CompleteOccurrence = dayOfTask => completeWithUndo(editor, marker, badge, dayOfTask),
                        Reschedule = (value, repeat, remind) => ChangePlan(badge, value, repeat, remind),
                        Series = badge, Remind = HasReminder(badge),
                        SkipOccurrence = dayOfTask => SkipDailyOccurrence(badge, dayOfTask),
                        Complete = () => completeWithUndo(editor, marker, badge, null),
                                                Open = () => {
                            show();
                            editor.Focus();
                            editor.Selection.Select(bodyStart, line.ContentEnd);
                            editor.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                                Rect target = marker.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                                if (!target.IsEmpty) editor.ScrollToVerticalOffset(editor.VerticalOffset + target.Top - 24);
                            }));
                        }
                    };
                }).Where(hit => hit != null).ToArray();
                searchSources.Add(searchSource);
                dailyEditors.Add(editor);
                ((Button)note.FindName("SearchNotes")).Click += (sender, args) => SearchNotes(host, searchSources);
                entry.Click += (sender, args) => show();
                ((Button)note.FindName("CloseNote")).Click += (sender, args) => host.Hide();
                ((DockPanel)note.FindName("Handle")).MouseLeftButtonDown += (sender, args) => { host.DragMove(); SnapToScreenEdge(host); saveBounds(); };
                bool updatingTasks = false;
                bool categoryDeleted = false;
                editor.TextChanged += (s, e) => {
                    if (updatingTasks || categoryDeleted) return;
                    updatingTasks = true;
                    try {
                        NormalizeTasks(editor);
                        SeparateCompletedTasks(editor.Document);
                                                string pending = richPath + ".tmp";
                        using (var output = File.Create(pending)) NoteRange(editor).Save(output, DataFormats.XamlPackage);
                        if (File.Exists(richPath)) File.Replace(pending, richPath, null);
                        else File.Move(pending, richPath);
                        updateLabel();
                    } catch (IOException error) { MessageBox.Show(host, error.Message, "保存便笺失败"); }
                    catch (UnauthorizedAccessException error) { MessageBox.Show(host, error.Message, "保存便笺失败"); }
                    finally { updatingTasks = false; }
                };
                ((Button)note.FindName("DeleteNote")).Click += (s, e) => {
                    if (MessageBox.Show(host, "将分类「" + title + "」移到最近删除？", "删除分类", MessageBoxButton.YesNo,
                        MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    try { RecycleCategory(path, folder, title); }
                    catch (IOException error) { MessageBox.Show(host, error.Message, "删除分类失败"); return; }
                    catch (UnauthorizedAccessException error) { MessageBox.Show(host, error.Message, "删除分类失败"); return; }
                                        categoryDeleted = true;
                    bool returnToOverview = categories.SelectedItem == category || content.Content == pane ||
                        overviewCategory == quickCategory.Id;
                    searchSources.Remove(searchSource);
                    dailyEditors.Remove(editor);
                    quickCategories.Remove(quickCategory);
                    bool wasOpeningEditor = openingCategoryEditor;
                    openingCategoryEditor = true;
                    try { RemoveCategoryEntries(categories, category, list, entry); }
                    finally { openingCategoryEditor = wasOpeningEditor; }
                    if (returnToOverview)
                        host.Dispatcher.BeginInvoke(DispatcherPriority.Background, showOverview);
                                    };
                list.Enabled = true;
                note.Content = null;
                return show;
            };
            showRecentlyDeleted = () => {
                try {
                    string selected = SelectDeletedCategory(host, folder);
                    if (selected == null) return;
                    string restored = Path.Combine(folder, Path.GetFileName(selected));
                    string originalName = Path.ChangeExtension(selected, ".name");
                    string label = Path.Combine(Path.GetDirectoryName(selected), "category.label");
                    if (!File.Exists(originalName) && File.Exists(label)) File.Copy(label, originalName);
                    MoveCategoryFiles(CategoryFiles(selected), folder);
                    attach(restored);
                    showOverview();
                } catch (IOException error) { MessageBox.Show(host, error.Message, "恢复分类失败"); }
                catch (UnauthorizedAccessException error) { MessageBox.Show(host, error.Message, "恢复分类失败"); }
            };
            menu.Items.Insert(0, new Forms.ToolStripMenuItem("备份便笺…", null, (sender, args) => ExportNotes(host, folder)));
            menu.Items.Insert(1, new Forms.ToolStripMenuItem("恢复备份…", null, (sender, args) => QueueNotesRestore(host, folder)));
            Action add = () => {
                string path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllText(path, "");
                attach(path)();
            };
            create.Text = "新建分类";
            create.Click += (s, e) => add();
            addCategory.Click += (s, e) => add();
            menu.Items.Insert(0, new Forms.ToolStripMenuItem("打开便笺", null, (s, e) => showOverview()));
            list.Enabled = false;
            foreach (string path in Directory.GetFiles(folder, "*.txt").OrderBy(File.GetCreationTimeUtc).ThenBy(path => path))
                attach(path);
            tray.Icon = System.Drawing.SystemIcons.Application;
            tray.Text = "桌面便笺";
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => {
                if (e.Button == Forms.MouseButtons.Left) menu.Show(Forms.Cursor.Position);
            };
            tray.Visible = true;
            showOverview();
            string firstRunFlag = Path.Combine(folder, "windows-first-run-guide.pref");
            if (!File.Exists(firstRunFlag)) {
                host.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => {
                    openGuide();
                    try { File.WriteAllText(firstRunFlag, "seen"); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }));
            }
            return app.Run();
        }
    }
}
