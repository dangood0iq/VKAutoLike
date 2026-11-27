using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

namespace VkAutoLike
{
    sealed class App : Form
    {
        readonly TextBox group = new TextBox(), chats = new TextBox(), community = new TextBox(),
            user = new TextBox(), paste = new TextBox(), log = new TextBox();
        readonly ListBox queue = new ListBox();
        readonly Button save = new Button(), start = new Button(), pause = new Button(),
            check = new Button();
        readonly CheckBox dark = new CheckBox();
        readonly Label status = new Label();
        readonly Settings settings;
        readonly List<Action> translations = new List<Action>();
        readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        CancellationTokenSource watch, checking;
        bool closing;

        [STAThread]
        static void Main()
        {
            bool first;
            using (var instance = new Mutex(true, @"Local\VKAutoLike", out first))
            {
                if (!first) { MessageBox.Show("VK AutoLike уже запущен."); return; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
                try { Application.Run(new App()); }
                catch { MessageBox.Show("Не удалось открыть локальные данные VK AutoLike."); }
            }
        }

        internal App()
        {
            settings = Local.Load();
            Text = "VK AutoLike";
            Font = new Font("Segoe UI", 10);
            ClientSize = new Size(770, 650);
            MinimumSize = new Size(650, 625);
            StartPosition = FormStartPosition.CenterScreen;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20),
                ColumnCount = 1, RowCount = 13 };
            for (int i = 0; i < 13; i++)
                layout.RowStyles.Add(new RowStyle(i == 9 ? SizeType.Percent : SizeType.Absolute,
                    i == 9 ? 100 : i == 12 ? 90 : i == 0 ? 44 : 34));
            Controls.Add(layout);

            var title = new Label { Text = "VK AutoLike", Font = new Font("Segoe UI", 20, FontStyle.Bold),
                AutoSize = true, Margin = new Padding(0) };
            layout.Controls.Add(title, 0, 0);
            Field(layout, 1, "ID сообщества", "Community ID", group);
            Field(layout, 2, "ID бесед через запятую", "Chat IDs, comma-separated", chats);
            Field(layout, 3, "Ключ сообщества", "Community access token", community);
            Field(layout, 4, "Ключ пользователя (проверка)", "User token (like check)", user);
            community.UseSystemPasswordChar = user.UseSystemPasswordChar = true;
            group.Text = settings.Group;
            chats.Text = settings.Chats;
            community.AccessibleDescription = "Вставьте ключ сообщества из настроек VK";
            user.AccessibleDescription = "Необязательно. Используйте ключ с разрешённым доступом к likes.isLiked";
            if (Local.Token("community.dpapi").Length != 0) community.AccessibleDescription = "Ключ сохранён";
            if (Local.Token("user.dpapi").Length != 0) user.AccessibleDescription = "Ключ сохранён";

            var actions = Bar(layout, 5);
            ButtonIn(actions, save, "Сохранить", "Save", (s, e) => Try(Save));
            ButtonIn(actions, new Button(), "Удалить ключи", "Delete tokens", (s, e) => Try(() =>
            {
                Stop();
                Local.Token("community.dpapi", "");
                Local.Token("user.dpapi", "");
                community.Clear();
                user.Clear();
                Report(T("Сохранённые ключи удалены.", "Saved tokens deleted."));
            }));
            Bind(dark, "Тёмная тема", "Dark theme");
            dark.AutoSize = true;
            dark.Checked = settings.Dark;
            dark.CheckedChanged += (s, e) => Try(() =>
            {
                settings.Dark = dark.Checked;
                ApplyTheme(this);
                Local.Save(settings);
            });
            actions.Controls.Add(dark);
            var language = new Button();
            ButtonIn(actions, language, "English", "Русский", (s, e) => Try(() =>
            {
                settings.English = !settings.English;
                foreach (Action translate in translations) translate();
                UpdateStatus();
                Local.Save(settings);
            }));

            var monitor = Bar(layout, 6);
            ButtonIn(monitor, start, "Отслеживать", "Watch", async (s, e) => await Monitor());
            ButtonIn(monitor, pause, "Пауза", "Pause", (s, e) => Stop());
            pause.Enabled = false;
            status.AutoSize = true;
            status.Margin = new Padding(8, 6, 0, 0);
            UpdateStatus();
            monitor.Controls.Add(status);
            ButtonIn(monitor, new Button(), "Где взять ключ?", "Where is my token?", (s, e) =>
                MessageBox.Show(this, T(
                    "В настройках сообщества VK откройте «Работа с API» → «Ключи доступа». Нужен ключ сообщества с доступом к сообщениям. Выбранные беседы должны быть доступны боту этого сообщества. Если у вас только ID бесед, можно вставлять ссылки на посты вручную.",
                    "In your VK community settings, go to API → Access tokens. Use a community token with messaging permission. The selected chats must be accessible to the community bot. If you only have chat IDs, you can still paste post links manually."), Text));

            Field(layout, 7, "Вставьте ссылки на посты", "Paste post links", paste);
            paste.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Import(); }
            };
            var posts = Bar(layout, 8);
            ButtonIn(posts, new Button(), "Добавить ссылки", "Add links", (s, e) => Import());
            ButtonIn(posts, new Button(), "Открыть в VK", "Open in VK", (s, e) => OpenPost());
            ButtonIn(posts, check, "Проверить лайк", "Check like", async (s, e) => await Check());
            queue.Dock = DockStyle.Fill;
            queue.IntegralHeight = false;
            queue.DoubleClick += (s, e) => OpenPost();
            layout.Controls.Add(queue, 0, 9);
            foreach (string post in settings.Posts)
                if (Posts.Valid(post) && seen.Add(post)) queue.Items.Add(post);
            var journal = new Label { AutoSize = true };
            Bind(journal, "Журнал текущего сеанса", "Session log");
            layout.Controls.Add(journal, 0, 10);
            log.Dock = DockStyle.Fill;
            log.ReadOnly = log.Multiline = true;
            log.ScrollBars = ScrollBars.Vertical;
            layout.SetRowSpan(log, 2);
            layout.Controls.Add(log, 0, 11);
            ApplyTheme(this);
            Report(T("Для чтения бесед нужны ID и ключ сообщества. Ссылки можно добавлять без ключа.",
                "Watching chats requires chat IDs and a community token. You can paste links without a token."));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing = true;
            Stop();
            base.OnFormClosing(e);
        }

        string T(string ru, string en) { return settings.English ? en : ru; }

        void Bind(Control control, string ru, string en)
        {
            Action translate = () => control.Text = T(ru, en);
            translations.Add(translate);
            translate();
        }

        string statusRu = "Ручной режим", statusEn = "Manual mode";

        void UpdateStatus() { status.Text = T(statusRu, statusEn); }

        void SetStatus(string ru, string en)
        {
            statusRu = ru;
            statusEn = en;
            UpdateStatus();
        }

        void Field(TableLayoutPanel layout, int row, string ru, string en, TextBox input)
        {
            var field = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), ColumnCount = 2 };
            field.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 245));
            field.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var label = new Label { AutoSize = true, Margin = new Padding(3, 5, 0, 0) };
            Bind(label, ru, en);
            Action translate = () => input.AccessibleName = T(ru, en);
            translations.Add(translate);
            translate();
            field.Controls.Add(label);
            input.Dock = DockStyle.Fill;
            field.Controls.Add(input);
            layout.Controls.Add(field, 0, row);
        }

        static FlowLayoutPanel Bar(TableLayoutPanel layout, int row)
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            layout.Controls.Add(bar, 0, row);
            return bar;
        }

        void ButtonIn(Control parent, Button button, string ru, string en, EventHandler click)
        {
            Bind(button, ru, en);
            button.AutoSize = true;
            button.FlatStyle = FlatStyle.Flat;
            button.Click += click;
            parent.Controls.Add(button);
        }

        void ApplyTheme(Control control)
        {
            bool input = control is TextBox || control is ListBox || control is Button;
            control.BackColor = dark.Checked
                ? (input ? Color.FromArgb(42, 48, 59) : Color.FromArgb(25, 29, 37))
                : (input ? Color.White : Color.FromArgb(241, 245, 250));
            control.ForeColor = dark.Checked ? Color.WhiteSmoke : Color.FromArgb(27, 38, 55);
            foreach (Control child in control.Controls) ApplyTheme(child);
        }

        void Try(Action action)
        {
            try { action(); }
            catch (FormatException error) { Report(error.Message); }
            catch { Report(T("Операция не выполнена. Проверьте доступ к локальным данным или браузеру.",
                "Could not complete the action. Check access to local storage or your browser.")); }
        }

        void Report(string message)
        {
            if (closing) return;
            if (log.TextLength > 24000) log.Clear();
            log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + message + Environment.NewLine);
        }

        void Save()
        {
            Posts.Chats(chats.Text, settings.English);
            settings.Group = group.Text.Trim();
            settings.Chats = chats.Text.Trim();
            Local.Save(settings);
            SaveToken(community, "community.dpapi");
            SaveToken(user, "user.dpapi");
            Report(T("Настройки сохранены.", "Settings saved."));
        }

        static void SaveToken(TextBox field, string name)
        {
            string value = field.Text.Trim();
            if (value.Length == 0) return;
            Local.Token(name, value);
            field.Clear();
            field.AccessibleDescription = "Ключ сохранён";
        }

        void Add(string post)
        {
            if (!seen.Add(post)) return;
            settings.Posts.Add(post);
            try { Local.Save(settings); }
            catch
            {
                settings.Posts.RemoveAt(settings.Posts.Count - 1);
                seen.Remove(post);
                throw;
            }
            queue.Items.Add(post);
            if (queue.SelectedIndex < 0) queue.SelectedIndex = 0;
            Report(T("Добавлен ", "Added ") + post);
        }

        void Import()
        {
            Try(() =>
            {
                bool found = false;
                foreach (string post in Posts.Find(paste.Text)) { Add(post); found = true; }
                if (found) paste.Clear();
                else Report(T("В тексте нет прямых ссылок на посты VK.", "No direct VK post links found."));
            });
        }

        string Selected() { return queue.SelectedItem as string; }

        void OpenPost()
        {
            string post = Selected();
            if (post == null) { Report(T("Выберите пост из списка.", "Select a post from the list.")); return; }
            Try(() => Process.Start(new ProcessStartInfo("https://vk.com/" + post) { UseShellExecute = true }));
        }

        void Stop()
        {
            if (watch != null) watch.Cancel();
            if (checking != null) checking.Cancel();
            if (!closing) SetStatus("Пауза", "Paused");
        }

        async System.Threading.Tasks.Task Monitor()
        {
            long id;
            if (!long.TryParse(group.Text, NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0)
            { Report(T("Укажите положительный ID сообщества.", "Enter a positive community ID.")); return; }
            using (var run = new CancellationTokenSource())
            {
                watch = run;
                start.Enabled = false;
                pause.Enabled = true;
                try
                {
                    var peers = Posts.Chats(chats.Text, settings.English);
                    if (peers.Count == 0) throw new VkError(T("Укажите ID бесед.", "Enter the chat IDs."));
                    Save();
                    string token = Local.Token("community.dpapi");
                    if (token.Length == 0) throw new VkError(T(
                        "Для чтения бесед нужен ключ доступа из настроек сообщества VK.",
                        "To watch chats, enter the access token from your VK community settings."));
                    SetStatus("Подключение к VK…", "Connecting to VK…");
                    await Vk.Watch(token, id, peers, () => SetStatus("Отслеживание", "Watching"), Add, run.Token);
                }
                catch (Exception error) { NetworkFailure(error, run); }
                finally
                {
                    watch = null;
                    if (!closing) { start.Enabled = true; pause.Enabled = checking != null; }
                }
            }
        }

        async System.Threading.Tasks.Task Check()
        {
            string post = Selected();
            if (post == null) { Report(T("Выберите пост из списка.", "Select a post from the list.")); return; }
            using (var run = new CancellationTokenSource())
            {
                checking = run;
                check.Enabled = false;
                pause.Enabled = true;
                try
                {
                    SaveToken(user, "user.dpapi");
                    string token = Local.Token("user.dpapi");
                    if (token.Length == 0) throw new VkError(T("Для проверки нужен разрешённый ключ пользователя.",
                        "Checking likes requires an authorized user token."));
                    string[] ids = post.Substring(4).Split('_');
                    var result = await Vk.Call("likes.isLiked", token,
                        "type=post&owner_id=" + ids[0] + "&item_id=" + ids[1], run.Token);
                    string liked = Vk.Str(result, "liked");
                    if (liked != "0" && liked != "1") throw new VkError(T("VK не вернул статус лайка.",
                        "VK did not return the like status."));
                    Report(post + (liked == "1" ? T(" · лайк уже стоит", " · already liked") : T(" · лайка нет", " · no like")));
                }
                catch (Exception error)
                {
                    if (!run.IsCancellationRequested)
                    {
                        NetworkFailure(error, run);
                        Stop();
                    }
                }
                finally
                {
                    checking = null;
                    if (!closing) { check.Enabled = true; pause.Enabled = watch != null; }
                }
            }
        }

        void NetworkFailure(Exception error, CancellationTokenSource run)
        {
            if (closing) return;
            SetStatus("Пауза", "Paused");
            if (run.IsCancellationRequested) Report(T("Отслеживание приостановлено.", "Monitoring paused."));
            else if (error is VkError) Report(T(error.Message, ((VkError)error).English));
            else if (error is FormatException) Report(error.Message);
            else Report(T("Операция прервана. Проверьте соединение и локальное хранилище.",
                "The operation stopped. Check your connection and local storage."));
        }
    }

}
