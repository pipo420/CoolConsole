using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace CoolConsole
{
    static class Native
    {
        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }

    class Program
    {
        const int Port = 47821;
        const int HotkeyId = 1;
        const uint ModControl = 0x2, ModNoRepeat = 0x4000, VkSpace = 0x20;
        const int WmHotkey = 0x0312;

        static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;
        static readonly object LogLock = new object();

        readonly PluginServer server = new PluginServer(Port, Log);
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        readonly Dictionary<int, DispatcherTimer> pending = new Dictionary<int, DispatcherTimer>();
        readonly Dictionary<int, Effect> describing = new Dictionary<int, Effect>();
        Application app;
        HwndSource sink;
        Native.WinEventProc foregroundProc;
        IntPtr foregroundHook;
        SearchWindow window;
        bool hotkeyOn;
        readonly PremiereWatch premiere = new PremiereWatch();
        int nextId;
        int nudgeId;

        [STAThread]
        static void Main()
        {
            bool first;
            using (new Mutex(true, "CoolConsolePremiere", out first))
            {
                if (!first) return;
                try { new Program().Run(); }
                catch (Exception ex)
                {
                    Log("Error fatal: " + ex);
                    MessageBox.Show(ex.Message, "CoolConsole");
                }
            }
        }

        static void Log(string text)
        {
            lock (LogLock)
                File.AppendAllText(Path.Combine(Folder, "coolconsole.log"), DateTime.Now.ToString("s") + "  " + text + "\r\n");
        }

        static CommandParser LoadParser()
        {
            string path = Path.Combine(Folder, "claves.txt");
            if (!File.Exists(path)) File.WriteAllText(path, CommandParser.DefaultAliases, Encoding.UTF8);
            return new CommandParser(File.ReadAllText(path));
        }

        static string HiddenList()
        {
            string path = Path.Combine(Folder, "ocultos.txt");
            if (!File.Exists(path)) File.WriteAllText(path, HiddenParams.Default, Encoding.UTF8);
            return File.ReadAllText(path);
        }

        // El icono va incrustado en el .exe (ver compilar.ps1).
        static System.Drawing.Icon LoadIcon(System.Drawing.Size size)
        {
            using (var stream = typeof(Program).Assembly.GetManifestResourceStream("CoolConsole.icono.ico"))
                return stream == null ? System.Drawing.SystemIcons.Application : new System.Drawing.Icon(stream, size);
        }

        static void Edit(string file) { Process.Start("notepad.exe", "\"" + Path.Combine(Folder, file) + "\""); }

        void Run()
        {
            app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) => { Log("Error: " + e.Exception); e.Handled = true; };

            window = new SearchWindow(LoadParser) { SendParams = SendParams, SendEffect = SendEffect, Describe = Describe, CancelPreview = CancelPreview, SendCommand = SendCommand, SendNudge = SendNudge };
            server.Received += m => app.Dispatcher.BeginInvoke((Action)(() => OnMessage(m)));
            server.ConnectionChanged += () => app.Dispatcher.BeginInvoke((Action)UpdateState);
            server.Start();

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Diagnóstico del clip seleccionado", null, (s, e) => Send(new { type = "diagnose", id = NewRequest() }));
            menu.Items.Add("Editar palabras clave", null, (s, e) => { LoadParser(); Edit("claves.txt"); });
            menu.Items.Add("Editar parámetros ocultos", null, (s, e) => { HiddenList(); Edit("ocultos.txt"); });
            menu.Items.Add("Salir", null, (s, e) => app.Shutdown());
            tray.Icon = LoadIcon(Forms.SystemInformation.SmallIconSize);
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            UpdateState();

            sink = new HwndSource(new HwndSourceParameters("CoolConsoleHotkey") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
            sink.AddHook(OnWindowMessage);
            foregroundProc = (h, ev, hwnd, o, c, t, time) => UpdateHotkey(hwnd);
            foregroundHook = Native.SetWinEventHook(3, 3, IntPtr.Zero, foregroundProc, 0, 0, 0);
            UpdateHotkey(Native.GetForegroundWindow());

            // Se cierra sola cuando se cierra Premiere (si llegó a verlo abierto).
            var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            watch.Tick += (s, e) => CheckPremiere();
            watch.Start();
            CheckPremiere();

            app.Run();

            SetHotkey(false);
            Native.UnhookWinEvent(foregroundHook);
            tray.Visible = false;
            tray.Dispose();
            server.Stop();
        }

        void CheckPremiere()
        {
            bool process = false, window = false;
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    if (!p.ProcessName.StartsWith("Adobe Premiere Pro")) continue;
                    process = true;
                    if (p.MainWindowHandle != IntPtr.Zero) window = true;
                }
            if (!premiere.Closed(process, window, server.Connected)) return;
            Log("Premiere se cerró: CoolConsole se cierra" + (process ? " (su proceso seguía en segundo plano)" : ""));
            app.Shutdown();
        }

        // ---------- Atajo: solo existe mientras Premiere está delante ----------

        void UpdateHotkey(IntPtr hwnd) { SetHotkey(IsPremiere(hwnd)); }

        static bool IsPremiere(IntPtr hwnd)
        {
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return false;
            try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName.StartsWith("Adobe Premiere Pro"); }
            catch (Exception) { return false; }
        }

        void SetHotkey(bool on)
        {
            if (on == hotkeyOn) return;
            if (on)
            {
                if (!Native.RegisterHotKey(sink.Handle, HotkeyId, ModControl | ModNoRepeat, VkSpace))
                {
                    Log("Otro programa ya usa Ctrl+Espacio (error " + Marshal.GetLastWin32Error() + ")");
                    return;
                }
            }
            else Native.UnregisterHotKey(sink.Handle, HotkeyId);
            hotkeyOn = on;
        }

        IntPtr OnWindowMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == WmHotkey)
            {
                handled = true;
                window.Open(Native.GetForegroundWindow(), server.Connected);
            }
            return IntPtr.Zero;
        }

        // ---------- Mensajes ----------

        void UpdateState()
        {
            tray.Text = server.Connected ? "CoolConsole: conectada a Premiere" : "CoolConsole: esperando al plugin";
            window.SetConnected(server.Connected);
        }

        int NewRequest(int seconds = 10)
        {
            int id = ++nextId;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (s, e) =>
            {
                Finish(id);
                Effect effect;
                if (describing.TryGetValue(id, out effect))
                {
                    describing.Remove(id);
                    window.ShowParamsError(effect, "Premiere no respondió");
                    CancelPreview(); // por si llega a aplicarlo tarde
                }
                else
                {
                    if (id == nudgeId) window.NudgeFailed();
                    Toast.Show("Premiere no respondió");
                }
            };
            pending[id] = timer;
            timer.Start();
            return id;
        }

        void Finish(int id)
        {
            DispatcherTimer timer;
            if (!pending.TryGetValue(id, out timer)) return;
            timer.Stop();
            pending.Remove(id);
        }

        void SendParams(List<Change> changes) { Send(new { type = "params", id = NewRequest(AnimationTimeout), changes = changes }); }
        void SendEffect(Effect effect, List<EffectValue> values, bool fromPreview)
        {
            Send(new { type = "effect", id = NewRequest(), effect = effect, values = values ?? new List<EffectValue>(), fromPreview = fromPreview });
        }

        // Crear cientos de keyframes puede tardar más que un cambio normal.
        const int AnimationTimeout = 60;

        void SendCommand(ParseResult c) { Send(new { type = "command", id = NewRequest(AnimationTimeout), name = c.Command, amount = c.Amount, side = c.Side }); }

        void SendNudge(EffectParam param, double value)
        {
            nudgeId = NewRequest();
            Send(new { type = "nudge", id = nudgeId, index = param.index, kind = param.kind, v = value });
        }

        void CancelPreview() { Send(new { type = "cancel", id = NewRequest() }); }

        // Aplica el efecto para poder leer sus parámetros (Premiere no los da antes).
        void Describe(Effect effect)
        {
            int id = NewRequest();
            describing[id] = effect;
            Send(new { type = "describe", id = id, effect = effect });
        }

        async void Send(object message)
        {
            int id = nextId;
            if (await server.Send(message)) return;
            Finish(id);
            Effect effect;
            if (describing.TryGetValue(id, out effect))
            {
                describing.Remove(id);
                window.ShowParamsError(effect, "El plugin no está conectado");
            }
            else
            {
                if (id == nudgeId) window.NudgeFailed();
                Toast.Show("El plugin no está conectado. Abre el panel CoolConsole en Premiere.");
            }
        }

        void OnMessage(PluginMessage m)
        {
            if (m.type == "effects")
            {
                window.Effects = m.effects ?? new List<Effect>();
                Log("Efectos recibidos: " + window.Effects.Count);
            }
            else if (m.type == "diagnosis")
            {
                File.WriteAllText(Path.Combine(Folder, "diagnostico.txt"), m.text ?? "", Encoding.UTF8);
                Log("Diagnóstico guardado");
            }
            else if (m.type == "params")
            {
                Finish(m.id);
                Effect effect;
                if (!describing.TryGetValue(m.id, out effect)) return;
                describing.Remove(m.id);
                if (!m.ok) { window.ShowParamsError(effect, m.message); return; }
                window.ShowParams(effect, HiddenParams.Filter(m.@params ?? new List<EffectParam>(), HiddenList()));
            }
            else if (m.type == "nudged")
            {
                Finish(m.id);
                if (!m.ok) Log("Fallo al ajustar: " + m.message);
                if (m.id == nudgeId) window.NudgeDone(m.index, m.value, m.ok ? null : m.message);
            }
            else if (m.type == "result")
            {
                Finish(m.id);
                Log((m.ok ? "OK: " : "Fallo: ") + m.message);
                if (!m.ok) Toast.Show(m.message);
            }
        }
    }

    static class Ui
    {
        public static readonly Brush Back = Freeze(Color.FromRgb(0x23, 0x23, 0x26));
        public static readonly Brush Border = Freeze(Color.FromRgb(0x48, 0x48, 0x4E));
        public static readonly Brush Text = Freeze(Color.FromRgb(0xF0, 0xF0, 0xF0));
        public static readonly Brush Dim = Freeze(Color.FromRgb(0xA0, 0xA0, 0xA8));
        public static readonly Brush Selected = Freeze(Color.FromRgb(0x2F, 0x5D, 0xA8));
        public static readonly Brush Error = Freeze(Color.FromRgb(0xFF, 0x8A, 0x80));

        static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static Border Frame(UIElement child)
        {
            return new Border { Background = Back, BorderBrush = Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = child };
        }

        /// <summary>Coloca la ventana junto al cursor, sin salirse de ese monitor.</summary>
        public static void PlaceAtCursor(Window w, double maxHeight)
        {
            double scale;
            using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96.0;
            var cursor = Forms.Cursor.Position;
            var area = Forms.Screen.FromPoint(cursor).WorkingArea;
            w.Left = Math.Max(area.Left / scale, Math.Min(cursor.X / scale + 8, area.Right / scale - w.Width));
            w.Top = Math.Max(area.Top / scale, Math.Min(cursor.Y / scale + 8, area.Bottom / scale - maxHeight));
        }
    }

    class SearchWindow : Window
    {
        const int MaxResults = 8;
        const string ParamsHelp = "← → ajusta (Shift 10, Ctrl 0.1), o escribe: blur 30 · Enter guarda · Esc lo quita";

        public List<Effect> Effects = new List<Effect>();
        public Action<List<Change>> SendParams;
        public Action<ParseResult> SendCommand;
        public Action<EffectParam, double> SendNudge;
        public Action<Effect, List<EffectValue>, bool> SendEffect;
        public Action<Effect> Describe;
        public Action CancelPreview;

        readonly Func<CommandParser> loadParser;
        readonly TextBox input;
        readonly TextBlock chip;
        readonly TextBlock placeholder;
        readonly TextBlock hint;
        readonly StackPanel list;
        CommandParser parser;
        List<Effect> results = new List<Effect>();
        ParseResult parsed = new ParseResult();
        IntPtr previous;
        int selected;
        bool connected;

        // Modo de parámetros (después de Tab sobre un efecto)
        Effect editing;
        List<EffectParam> effectParams;
        EffectParseResult effectParsed = new EffectParseResult();
        string paramsError;
        string savedQuery = "";
        int paramSelected;
        // Tab ya aplicó el efecto: si no se confirma con Enter, hay que quitarlo.
        bool previewApplied;

        // Ajuste con flechas: se envía un valor cada vez; si se mantiene pulsada, solo el último.
        readonly Dictionary<int, EffectValue> nudged = new Dictionary<int, EffectValue>();
        EffectParam nudgeWaiting;
        bool nudgeBusy;
        string nudgeError;

        readonly CommandHistory history = new CommandHistory();
        bool recalling; // el texto lo pone el historial, no el usuario

        public SearchWindow(Func<CommandParser> loadParser)
        {
            this.loadParser = loadParser;
            parser = loadParser();
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 460;
            SizeToContent = SizeToContent.Height;

            chip = new TextBlock { FontSize = 14, Foreground = Ui.Text, Background = Ui.Selected, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            input = new TextBox { FontSize = 20, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ui.Text, CaretBrush = Ui.Text, VerticalAlignment = VerticalAlignment.Center };
            placeholder = new TextBlock { Text = "Buscar efecto", FontSize = 20, Foreground = Ui.Text, Opacity = 0.4, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            var field = new Grid();
            field.Children.Add(input);
            field.Children.Add(placeholder);
            var top = new DockPanel { Margin = new Thickness(14, 10, 14, 10) };
            DockPanel.SetDock(chip, Dock.Left);
            top.Children.Add(chip);
            top.Children.Add(field);
            hint = new TextBlock { FontSize = 12, Foreground = Ui.Dim, Margin = new Thickness(16, 0, 16, 10), TextWrapping = TextWrapping.Wrap };
            list = new StackPanel { Margin = new Thickness(6, 0, 6, 6) };
            var root = new StackPanel();
            root.Children.Add(top);
            root.Children.Add(hint);
            root.Children.Add(list);
            Content = Ui.Frame(root);

            input.TextChanged += (s, e) => { if (!recalling) history.Reset(); nudgeError = null; Refresh(); };
            PreviewKeyDown += OnKey;
            Deactivated += (s, e) => { DropPreview(); Hide(); };
        }

        void DropPreview()
        {
            if (!previewApplied) return;
            previewApplied = false;
            ResetNudge();
            CancelPreview();
        }

        bool InParams { get { return editing != null; } }

        public void SetConnected(bool value) { connected = value; if (IsVisible) Refresh(); }

        public void Open(IntPtr from, bool isConnected)
        {
            previous = from;
            connected = isConnected;
            parser = loadParser();
            LeaveParams("");
            history.Reset();
            Ui.PlaceAtCursor(this, 420);
            Show();
            Activate();
            input.Focus();
            Keyboard.Focus(input);
        }

        void CloseAndReturn()
        {
            Hide();
            Native.SetForegroundWindow(previous);
        }

        // ---------- Cambio de modo ----------

        void EnterParams(Effect effect)
        {
            savedQuery = input.Text;
            editing = effect;
            effectParams = null;
            paramsError = null;
            ResetNudge();
            previewApplied = true;
            chip.Text = effect.name + "  ›";
            chip.Visibility = Visibility.Visible;
            input.Text = "";
            Refresh();
            Describe(effect);
        }

        void LeaveParams(string query)
        {
            DropPreview();
            editing = null;
            effectParams = null;
            chip.Visibility = Visibility.Collapsed;
            input.Text = query;
            input.CaretIndex = query.Length;
            Refresh();
        }

        void ResetNudge()
        {
            nudged.Clear();
            nudgeWaiting = null;
            nudgeBusy = false;
            nudgeError = null;
        }

        void Nudge(int direction)
        {
            var param = effectParams[paramSelected];
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 0.1 : 1;
            double next = EffectCommand.Nudge(param, direction, step);
            if (next == param.value) return;
            param.value = next;
            nudged[param.index] = new EffectValue { index = param.index, kind = param.kind, v = next };
            nudgeError = null;
            // Si quedaba otro parámetro por enviar, Enter lo manda igualmente: está en `nudged`.
            nudgeWaiting = param;
            PushNudge();
            Refresh();
        }

        void PushNudge()
        {
            if (nudgeBusy || nudgeWaiting == null) return;
            var param = nudgeWaiting;
            nudgeWaiting = null;
            nudgeBusy = true;
            SendNudge(param, param.value.Value);
        }

        /// <summary>El plugin aplicó el valor; `value` es el que quedó en Premiere.</summary>
        public void NudgeDone(int index, double? value, string error)
        {
            if (!nudgeBusy || !InParams || effectParams == null) return; // respuesta de un efecto ya cerrado
            nudgeBusy = false;
            var param = effectParams.FirstOrDefault(p => p.index == index);
            if (param != null && param != nudgeWaiting && value != null)
            {
                // Premiere puede limitar el valor (por ejemplo, un desenfoque no baja de 0).
                param.value = Math.Round(value.Value, 4);
                EffectValue kept;
                if (nudged.TryGetValue(index, out kept)) kept.v = param.value.Value;
            }
            nudgeError = error;
            PushNudge();
            Refresh();
        }

        public void NudgeFailed() { nudgeBusy = false; nudgeWaiting = null; }

        public void ShowParams(Effect effect, List<EffectParam> parameters)
        {
            if (editing == null || editing.kind != effect.kind || editing.id != effect.id) return;
            effectParams = parameters;
            paramSelected = Math.Max(0, parameters.FindIndex(p => p.Editable));
            Refresh();
        }

        public void ShowParamsError(Effect effect, string message)
        {
            if (editing == null || editing.kind != effect.kind || editing.id != effect.id) return;
            paramsError = message;
            previewApplied = false; // el plugin ya lo quitó o no llegó a aplicarlo
            Refresh();
        }

        // ---------- Dibujo ----------

        void Refresh()
        {
            hint.Foreground = Ui.Dim;
            bool empty = input.Text.Length == 0;
            placeholder.Visibility = empty && !InParams ? Visibility.Visible : Visibility.Collapsed;
            // Con la barra vacía solo se ve "Buscar efecto", salvo que haya que avisar de algo.
            hint.Visibility = empty && !InParams && connected ? Visibility.Collapsed : Visibility.Visible;
            if (InParams) { RefreshParams(); return; }

            parsed = parser.Parse(input.Text);
            results = parsed.Ok || parsed.Error != null || parsed.Command != null ? new List<Effect>() : EffectSearch.Find(Effects, input.Text, MaxResults);
            selected = 0;

            if (!connected) Warn("Sin conexión: abre el panel CoolConsole en Premiere");
            else if (parsed.Error != null) Warn(parsed.Error);
            else if (parsed.Command != null) hint.Text = CommandParser.DescribeCommand(parsed);
            else if (parsed.Ok) hint.Text = CommandParser.Describe(parsed.Changes);
            else if (input.Text.Trim().Length == 0) hint.Text = "";
            else hint.Text = results.Count == 0 ? "Sin resultados" : "Enter aplica a los clips seleccionados · Tab edita sus parámetros";
            Render();
        }

        void RefreshParams()
        {
            if (paramsError != null) { Warn(paramsError + ".  Borrar vuelve"); RenderParams(); return; }
            if (effectParams == null) { hint.Text = "Aplicando el efecto para leer sus parámetros…"; RenderParams(); return; }

            effectParsed = EffectCommand.Parse(input.Text, effectParams, paramSelected);
            if (!connected) Warn("Sin conexión: abre el panel CoolConsole en Premiere");
            else if (effectParsed.Error != null) Warn(effectParsed.Error);
            else if (nudgeError != null) Warn(nudgeError);
            else if (effectParsed.Pending != null) hint.Text = effectParsed.Pending;
            else if (effectParams.All(p => !p.Editable)) hint.Text = "Este efecto no tiene parámetros que se puedan editar aquí. Enter lo aplica";
            else hint.Text = ParamsHelp;
            RenderParams();
        }

        void Warn(string text) { hint.Text = text; hint.Foreground = Ui.Error; }

        static Border Row(string left, string right, bool isSelected, bool dim)
        {
            var row = new DockPanel();
            var r = new TextBlock { Text = right, Foreground = isSelected ? Ui.Text : Ui.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(r, Dock.Right);
            row.Children.Add(r);
            row.Children.Add(new TextBlock { Text = left, Foreground = dim ? Ui.Dim : Ui.Text, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            return new Border { Child = row, Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(6), Background = isSelected ? Ui.Selected : Brushes.Transparent };
        }

        void Render()
        {
            list.Children.Clear();
            for (int i = 0; i < results.Count; i++)
            {
                int index = i;
                var box = Row(results[i].name, results[i].kind == "audio" ? "Audio" : "Video", i == selected, false);
                box.MouseLeftButtonUp += (s, e) => { selected = index; Accept(); };
                list.Children.Add(box);
            }
        }

        void RenderParams()
        {
            list.Children.Clear();
            if (effectParams == null) return;
            var chosen = effectParsed.Ok ? effectParsed.Values.ToDictionary(v => v.index) : new Dictionary<int, EffectValue>();
            for (int i = 0; i < effectParams.Count; i++)
            {
                int index = i;
                var p = effectParams[i];
                string right;
                EffectValue value;
                if (!p.Editable) right = "—";
                else if (chosen.TryGetValue(p.index, out value))
                    right = value.to != null || p.value == null
                        ? EffectCommand.Describe(value, p)
                        : EffectCommand.ShowValue(p, p.value.Value) + "  →  " + EffectCommand.ShowValue(p, value.v);
                else right = p.value == null ? "" : EffectCommand.ShowValue(p, p.value.Value);
                var box = Row(p.name, right, i == paramSelected && p.Editable, !p.Editable);
                if (p.Editable) box.MouseLeftButtonUp += (s, e) => { paramSelected = index; Refresh(); input.Focus(); };
                list.Children.Add(box);
            }
        }

        // ---------- Teclado ----------

        void OnKey(object sender, KeyEventArgs e)
        {
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (e.Key == Key.Escape) { DropPreview(); CloseAndReturn(); }
            else if (e.Key == Key.Enter) Accept();
            else if (e.Key == Key.Up && !InParams && (history.Browsing || input.Text.Length == 0)) Recall(history.Older());
            else if (e.Key == Key.Down && !InParams && history.Browsing) Recall(history.Newer());
            else if (e.Key == Key.Down) Move(1);
            else if (e.Key == Key.Up) Move(-1);
            else if ((e.Key == Key.Left || e.Key == Key.Right) && CanNudge) Nudge(e.Key == Key.Right ? 1 : -1);
            else if (e.Key == Key.Tab)
            {
                if (InParams) Move(shift ? -1 : 1);
                else if (results.Count > 0) EnterParams(results[selected]);
            }
            else if (e.Key == Key.Back && InParams && input.Text.Length == 0) LeaveParams(savedQuery);
            else return;
            e.Handled = true;
        }

        // Con texto escrito, izquierda y derecha mueven el cursor del texto.
        bool CanNudge
        {
            get { return InParams && connected && input.Text.Length == 0 && paramsError == null && effectParams != null && paramSelected < effectParams.Count && effectParams[paramSelected].Editable; }
        }

        void Recall(string text)
        {
            if (text == null) return;
            recalling = true;
            input.Text = text;
            input.CaretIndex = text.Length;
            recalling = false;
        }

        void Move(int step)
        {
            if (InParams)
            {
                if (effectParams == null || !effectParams.Any(p => p.Editable)) return;
                int i = paramSelected;
                do { i = (i + step + effectParams.Count) % effectParams.Count; } while (!effectParams[i].Editable);
                paramSelected = i;
                Refresh();
                return;
            }
            if (results.Count == 0) return;
            selected = (selected + step + results.Count) % results.Count;
            Render();
        }

        void Accept()
        {
            if (!connected) return;
            if (InParams)
            {
                if (paramsError != null || effectParams == null || !effectParsed.Ok) return;
                var effect = editing;
                // Lo escrito manda sobre lo ajustado con flechas.
                var values = effectParsed.Values.Concat(nudged.Values.Where(n => effectParsed.Values.All(v => v.index != n.index))).ToList();
                history.Add(effect.name);
                ResetNudge();
                previewApplied = false; // se queda: no hay que quitarlo al cerrar
                CloseAndReturn();
                SendEffect(effect, values, true);
            }
            else if (parsed.Command != null)
            {
                var command = parsed;
                history.Add(input.Text);
                CloseAndReturn();
                SendCommand(command);
            }
            else if (parsed.Ok)
            {
                var changes = parsed.Changes;
                history.Add(input.Text);
                CloseAndReturn();
                SendParams(changes);
            }
            else if (results.Count > 0)
            {
                var effect = results[selected];
                history.Add(effect.name);
                CloseAndReturn();
                SendEffect(effect, null, false);
            }
        }
    }

    /// <summary>Aviso breve que no quita el foco a Premiere.</summary>
    static class Toast
    {
        public static void Show(string text)
        {
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, Topmost = true, ShowActivated = false, Focusable = false,
                Width = 380, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                Content = Ui.Frame(new TextBlock { Text = text, Foreground = Ui.Text, FontSize = 13, Margin = new Thickness(14, 10, 14, 10), TextWrapping = TextWrapping.Wrap })
            };
            Ui.PlaceAtCursor(w, 120);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            timer.Tick += (s, e) => { timer.Stop(); w.Close(); };
            w.Show();
            timer.Start();
        }
    }
}
