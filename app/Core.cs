using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CoolConsole
{
    public class Change
    {
        public string p { get; set; }
        public string op { get; set; }
        /// <summary>Valor, o inicio de un rango; null en "s to 120" (parte del valor actual).</summary>
        public double? v { get; set; }
        /// <summary>Valor final de un rango ("s 100 > 120"); null si es un valor único.</summary>
        public double? to { get; set; }
    }

    public class Effect
    {
        public string kind { get; set; }
        public string id { get; set; }
        public string name { get; set; }
    }

    public class ParseResult
    {
        public List<Change> Changes;
        /// <summary>Comando sin valores, como "fit" o "gap".</summary>
        public string Command;
        public string Error;
        public bool Ok { get { return Changes != null; } }
    }

    /// <summary>Interpreta líneas como "s 120 o 50", "s += 10" o "s 100 > 120" o "s to 120".</summary>
    public class CommandParser
    {
        public const string DefaultAliases =
            "# Palabras clave: una por línea, con el formato  clave = parámetro\r\n" +
            "# Parámetros: scale, opacity, volume, rotation, x, y\r\n" +
            "s = scale\r\nescala = scale\r\no = opacity\r\nopacidad = opacity\r\n" +
            "v = volume\r\nvolumen = volume\r\nr = rotation\r\nrotacion = rotation\r\nx = x\r\ny = y\r\n";

        static readonly string[] Known = { "scale", "opacity", "volume", "rotation", "x", "y" };
        const string Number = @"[+-]?(\d+([.,]\d+)?|[.,]\d+)";
        static readonly Regex Token = new Regex(
            @"\G\s*(?<key>\p{L}+)\s*(?<op>\+=|-=|=)?\s*" +
            @"(?:(?<num>" + Number + @")(\s*(>|to)\s*(?<to>" + Number + @"))?|(>|to)\s*(?<to>" + Number + @"))(?=\s|\p{L}|>|$)",
            RegexOptions.IgnoreCase);

        readonly Dictionary<string, string> aliases = new Dictionary<string, string>();

        public CommandParser(string aliasText)
        {
            foreach (var raw in aliasText.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split('=');
                if (parts.Length != 2) continue;
                var target = parts[1].Trim().ToLowerInvariant();
                if (Known.Contains(target)) aliases[TextUtil.Fold(parts[0].Trim())] = target;
            }
        }

        /// <summary>Comandos de una palabra y lo que hacen.</summary>
        public static readonly Dictionary<string, string> Commands = new Dictionary<string, string> {
            { "fit", "Ajustar la escala al cuadro (como Set to Frame Size)" },
            { "gap", "Cerrar los huecos entre los clips seleccionados" },
        };

        public ParseResult Parse(string text)
        {
            var result = new ParseResult();
            string word = TextUtil.Fold(text.Trim());
            if (Commands.ContainsKey(word)) { result.Command = word; return result; }
            var changes = new List<Change>();
            int pos = 0;
            text = text.TrimEnd();
            while (pos < text.Length)
            {
                var m = Token.Match(text, pos);
                if (!m.Success)
                {
                    if (changes.Count > 0) result.Error = "No entiendo: " + text.Substring(pos).Trim();
                    return result;
                }
                string target;
                if (!aliases.TryGetValue(TextUtil.Fold(m.Groups["key"].Value), out target))
                {
                    if (changes.Count > 0) result.Error = "No conozco la clave: " + m.Groups["key"].Value;
                    return result;
                }
                double? value = m.Groups["num"].Success ? ToDouble(m.Groups["num"].Value) : (double?)null;
                double? to = m.Groups["to"].Success ? ToDouble(m.Groups["to"].Value) : (double?)null;
                string op = m.Groups["op"].Value;
                if (op == "-=") value = -value;
                bool relative = op == "+=" || op == "-=";
                if (relative && (to != null || value == null))
                {
                    result.Error = "Un rango necesita dos valores fijos, como s 100 > 120";
                    return result;
                }
                if (!relative && (value < 0 || to < 0) && (target == "scale" || target == "opacity"))
                {
                    result.Error = "Ese valor no puede ser negativo. Para restar usa -=";
                    return result;
                }
                changes.Add(new Change { p = target, op = relative ? "add" : "set", v = value, to = to });
                pos = m.Index + m.Length;
            }
            if (changes.Count > 0) result.Changes = changes;
            return result;
        }

        static double ToDouble(string text)
        {
            return double.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        /// <summary>Atajo más corto de cada parámetro: "s escala · o opacidad · …".</summary>
        public string Shortcuts()
        {
            var labels = new[] {
                new[] { "scale", "escala" }, new[] { "opacity", "opacidad" }, new[] { "volume", "volumen" },
                new[] { "rotation", "rotación" }, new[] { "x", "posición x" }, new[] { "y", "posición y" } };
            var parts = new List<string>();
            foreach (var l in labels)
            {
                var key = aliases.Where(a => a.Value == l[0]).Select(a => a.Key).OrderBy(k => k.Length).FirstOrDefault();
                if (key != null) parts.Add(key + " " + l[1]);
            }
            return string.Join("   ·   ", parts);
        }

        static string Show(double value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }

        public static string Describe(IEnumerable<Change> changes)
        {
            var names = new Dictionary<string, string> {
                { "scale", "Escala" }, { "opacity", "Opacidad" }, { "volume", "Volumen" },
                { "rotation", "Rotación" }, { "x", "X" }, { "y", "Y" } };
            var units = new Dictionary<string, string> {
                { "scale", "" }, { "opacity", " %" }, { "volume", " dB" },
                { "rotation", "°" }, { "x", " px" }, { "y", " px" } };
            return string.Join("   ·   ", changes.Select(c =>
            {
                if (c.to != null) return names[c.p] + " de " + (c.v == null ? "su valor actual" : Show(c.v.Value)) + " a " + Show(c.to.Value) + units[c.p] + " en todo el clip";
                if (c.op == "add") return names[c.p] + (c.v < 0 ? " − " : " + ") + Show(Math.Abs(c.v.Value)) + units[c.p];
                return names[c.p] + " → " + Show(c.v.Value) + units[c.p];
            }));
        }
    }

    public static class TextUtil
    {
        /// <summary>Minúsculas y sin acentos.</summary>
        public static string Fold(string text)
        {
            var sb = new StringBuilder();
            foreach (char ch in text.Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString();
        }
    }

    public static class EffectSearch
    {
        public static List<Effect> Find(IEnumerable<Effect> effects, string query, int max)
        {
            string q = TextUtil.Fold(query.Trim());
            if (q.Length == 0) return new List<Effect>();
            return effects
                .Select(e => new { Effect = e, Score = Score(TextUtil.Fold(e.name), q) })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenBy(x => x.Effect.name.Length).ThenBy(x => x.Effect.name)
                .Take(max).Select(x => x.Effect).ToList();
        }

        static int Score(string name, string q)
        {
            if (name == q) return 100;
            if (name.StartsWith(q)) return 90;
            var words = name.Split(new[] { ' ', '-', '(', ')', '/', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Any(w => w.StartsWith(q))) return 80;
            var parts = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.All(p => words.Any(w => w.StartsWith(p)))) return 70;
            if (new string(words.Select(w => w[0]).ToArray()).StartsWith(q)) return 60;
            if (name.Contains(q)) return 50;
            int i = 0;
            foreach (char ch in name) if (i < q.Length && ch == q[i]) i++;
            return q.Length >= 3 && i == q.Length ? 10 : 0;
        }
    }

    /// <summary>Parámetro de un efecto, tal como lo describe el plugin.</summary>
    public class EffectParam
    {
        public int index { get; set; }
        public string name { get; set; }
        /// <summary>Valor por defecto; null si no es numérico.</summary>
        public double? value { get; set; }
        /// <summary>"number", "bool" u "other" (no editable desde la barra).</summary>
        public string kind { get; set; }
        public bool Editable { get { return kind == "number" || kind == "bool"; } }
    }

    /// <summary>
    /// Parámetros internos que Premiere no muestra en Effect Controls pero la API sí entrega.
    /// No hay forma de saber cuáles son ocultos, así que se quitan por nombre.
    /// </summary>
    public static class HiddenParams
    {
        public const string Default =
            "# Parámetros que no se muestran en la barra (uno por línea, sin distinguir mayúsculas)\r\n" +
            "Error occurred\r\nControls\r\nApplied Version\r\nOverlays Enabled\r\n" +
            "Sequence Width\r\nSequence Height\r\nSequence Pixel Ratio\r\n";

        public static List<EffectParam> Filter(IEnumerable<EffectParam> parameters, string listText)
        {
            var hidden = new HashSet<string>(listText.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && l[0] != '#')
                .Select(TextUtil.Fold));
            return parameters.Where(p => !hidden.Contains(TextUtil.Fold(p.name.Trim()))).ToList();
        }
    }

    public class EffectValue
    {
        public int index { get; set; }
        public string kind { get; set; }
        public double v { get; set; }
        public double? to { get; set; }
    }

    public class EffectParseResult
    {
        public List<EffectValue> Values = new List<EffectValue>();
        public string Error;
        /// <summary>Aviso que no es un error, como un nombre sin valor todavía.</summary>
        public string Pending;
        public bool Ok { get { return Error == null && Pending == null; } }
    }

    /// <summary>Interpreta "30", "blur 30", "blur 0 > 30" o "blur to 30" para los parámetros de un efecto.</summary>
    public static class EffectCommand
    {
        const string Number = @"[+-]?(\d+([.,]\d+)?|[.,]\d+)";
        static readonly Regex Token = new Regex(
            @"\G\s*(?<name>\p{L}[\p{L}\s]*?)?\s*" +
            @"(?:(?<num>" + Number + @")(\s*(>|to)\s*(?<to>" + Number + @"))?|(?<![\p{L}])(>|to)\s*(?<to>" + Number + @"))" +
            @"(?=\s|\p{L}|>|$)", RegexOptions.IgnoreCase);

        public static EffectParseResult Parse(string text, IList<EffectParam> parameters, int selected)
        {
            var result = new EffectParseResult();
            var byIndex = new Dictionary<int, EffectValue>();
            int pos = 0;
            text = text.TrimEnd();
            while (pos < text.Length)
            {
                var m = Token.Match(text, pos);
                if (!m.Success)
                {
                    string rest = text.Substring(pos).Trim();
                    var named = Regex.IsMatch(rest, @"^\p{L}[\p{L}\s]*$") ? Find(parameters, rest) : null;
                    if (named != null) result.Pending = named.name + ": escribe un valor";
                    else result.Error = "No entiendo: " + rest;
                    return result;
                }
                string name = m.Groups["name"].Value.Trim();
                // "to 50" es un rango sobre el parámetro marcado, no un parámetro llamado "to…".
                bool bareTo = name.Equals("to", StringComparison.OrdinalIgnoreCase) && m.Groups["num"].Success && !m.Groups["to"].Success;
                if (bareTo) name = "";
                EffectParam param;
                if (name.Length > 0)
                {
                    param = Find(parameters, name);
                    if (param == null) { result.Error = "Este efecto no tiene el parámetro \"" + name + "\""; return result; }
                }
                else
                {
                    param = selected >= 0 && selected < parameters.Count ? parameters[selected] : null;
                    if (param == null) { result.Error = "Elige un parámetro con las flechas"; return result; }
                }
                if (!param.Editable) { result.Error = param.name + " no se puede editar desde aquí"; return result; }

                double? to = m.Groups["to"].Success ? ToDouble(m.Groups["to"].Value) : (double?)null;
                double? v = m.Groups["num"].Success ? ToDouble(m.Groups["num"].Value) : param.value;
                if (bareTo) { to = v; v = param.value; }
                if (v == null) { result.Error = param.name + ": no conozco su valor actual; escribe los dos valores"; return result; }
                if (param.kind == "bool" && to != null) { result.Error = param.name + " es una casilla: no se puede animar"; return result; }
                if (param.kind == "bool") v = v.Value != 0 ? 1 : 0;
                byIndex[param.index] = new EffectValue { index = param.index, kind = param.kind, v = v.Value, to = to };
                pos = m.Index + m.Length;
            }
            result.Values = byIndex.Values.ToList();
            return result;
        }

        /// <summary>Busca por el inicio del nombre o de sus palabras: "rep" encuentra "Repeat Edge Pixels".</summary>
        public static EffectParam Find(IList<EffectParam> parameters, string query)
        {
            string q = TextUtil.Fold(query.Trim());
            var parts = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Func<EffectParam, int> score = p =>
            {
                string n = TextUtil.Fold(p.name);
                var words = n.Split(new[] { ' ', '-', '(', ')', '/', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (n == q) return 4;
                if (n.StartsWith(q)) return 3;
                if (words.Any(w => w.StartsWith(q))) return 2;
                if (parts.All(x => words.Any(w => w.StartsWith(x)))) return 1;
                return 0;
            };
            return parameters.Where(p => p.Editable)
                .Select(p => new { p, s = score(p) }).Where(x => x.s > 0)
                .OrderByDescending(x => x.s).Select(x => x.p).FirstOrDefault();
        }

        public static string ShowValue(EffectParam param, double value)
        {
            if (param.kind == "bool") return value != 0 ? "sí" : "no";
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public static string Describe(EffectValue value, EffectParam param)
        {
            return value.to == null
                ? ShowValue(param, value.v)
                : ShowValue(param, value.v) + " > " + ShowValue(param, value.to.Value) + "  (animado)";
        }

        static double ToDouble(string text)
        {
            return double.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }

    // Decide cuándo se ha cerrado Premiere. Su proceso puede seguir en segundo plano
    // después de cerrarse, así que cuenta la ventana y la conexión con el panel.
    public class PremiereWatch
    {
        // Comprobaciones seguidas sin ventana antes de darlo por cerrado
        // (al arrancar, Premiere pasa un momento sin ventana).
        public const int MaxMisses = 4;
        bool seen;
        int misses;

        public bool Closed(bool process, bool window, bool connected)
        {
            if (process && (window || connected)) { seen = true; misses = 0; return false; }
            if (!seen) return false;
            if (!process) return true;
            return ++misses >= MaxMisses;
        }
    }

    public class PluginMessage
    {
        public List<EffectParam> @params { get; set; }
        public string type { get; set; }
        public int id { get; set; }
        public bool ok { get; set; }
        public string message { get; set; }
        public string text { get; set; }
        public List<Effect> effects { get; set; }
    }

    /// <summary>Servidor WebSocket local al que se conecta el plugin.</summary>
    public class PluginServer
    {
        readonly HttpListener listener = new HttpListener();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        readonly Action<string> log;
        volatile WebSocket client;

        public event Action<PluginMessage> Received;
        public event Action ConnectionChanged;
        public bool Connected { get { var c = client; return c != null && c.State == WebSocketState.Open; } }

        public PluginServer(int port, Action<string> log)
        {
            this.log = log;
            listener.Prefixes.Add("http://localhost:" + port + "/");
        }

        public void Start()
        {
            listener.Start();
            Task.Run((Func<Task>)AcceptLoop);
        }

        public void Stop() { listener.Close(); }

        async Task AcceptLoop()
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (Exception) { return; }
                var ignored = Serve(context);
            }
        }

        async Task Serve(HttpListenerContext context)
        {
            WebSocket socket = null;
            try
            {
                // Una página web abierta en el navegador no debe poder conectarse.
                string origin = context.Request.Headers["Origin"] ?? "";
                bool fromWeb = origin.StartsWith("http://") || origin.StartsWith("https://");
                if (!context.Request.IsWebSocketRequest || fromWeb)
                {
                    log("Conexión rechazada. Origin: '" + origin + "'");
                    context.Response.StatusCode = 403;
                    context.Response.Close();
                    return;
                }
                socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                log("Plugin conectado. Origin: '" + origin + "'");
                client = socket;
                Raise();
                await ReadLoop(socket);
            }
            catch (Exception ex) { log("Conexión cerrada: " + ex.Message); }
            finally
            {
                if (socket != null)
                {
                    if (client == socket) client = null;
                    socket.Dispose();
                    Raise();
                }
            }
        }

        async Task ReadLoop(WebSocket socket)
        {
            var buffer = new byte[16384];
            while (socket.State == WebSocketState.Open)
            {
                using (var data = new MemoryStream())
                {
                    WebSocketReceiveResult part;
                    do
                    {
                        part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                        if (part.MessageType == WebSocketMessageType.Close) return;
                        data.Write(buffer, 0, part.Count);
                    } while (!part.EndOfMessage);
                    var message = json.Deserialize<PluginMessage>(Encoding.UTF8.GetString(data.ToArray()));
                    var handler = Received;
                    if (handler != null) handler(message);
                }
            }
        }

        public async Task<bool> Send(object message)
        {
            var socket = client;
            if (socket == null) return false;
            var bytes = Encoding.UTF8.GetBytes(json.Serialize(message));
            await sendLock.WaitAsync();
            try
            {
                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
                return true;
            }
            catch (Exception ex) { log("No se pudo enviar: " + ex.Message); return false; }
            finally { sendLock.Release(); }
        }

        void Raise()
        {
            var handler = ConnectionChanged;
            if (handler != null) handler();
        }
    }
}
