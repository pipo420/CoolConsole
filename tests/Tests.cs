using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using CoolConsole;

static class Tests
{
    static int failed;

    static void Check(string name, object actual, object expected)
    {
        bool ok = Equals(actual, expected);
        if (!ok) failed++;
        Console.WriteLine((ok ? "ok    " : "FALLO ") + name + (ok ? "" : "  esperado <" + expected + "> obtenido <" + actual + ">"));
    }

    static string P(string text)
    {
        var r = new CommandParser(CommandParser.DefaultAliases).Parse(text);
        if (r.Error != null) return "error";
        if (!r.Ok) return "busqueda";
        return string.Join(" ", r.Changes.Select(c => c.p + ":" + c.op + ":" + (c.v == null ? "actual" : c.v.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)) +
            (c.to == null ? "" : ">" + c.to.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    static int Main()
    {
        Check("simple", P("s 120"), "scale:set:120");
        Check("pegado", P("s120"), "scale:set:120");
        Check("mayúscula y palabra", P("Escala 80"), "scale:set:80");
        Check("acento", P("rotación 15"), "rotation:set:15");
        Check("varios", P("s 120 o 50 r 5"), "scale:set:120 opacity:set:50 rotation:set:5");
        Check("varios pegados", P("x960y540"), "x:set:960 y:set:540");
        Check("suma", P("s += 10"), "scale:add:10");
        Check("resta", P("s-=10"), "scale:add:-10");
        Check("volumen negativo es absoluto", P("v -6"), "volume:set:-6");
        Check("decimal con coma", P("s 99,5"), "scale:set:99.5");
        Check("escala negativa", P("s -10"), "error");
        Check("incompleto", P("s 120 o"), "error");
        Check("clave desconocida tras válida", P("s 120 q 5"), "error");
        Check("rango con >", P("s 100 > 120"), "scale:set:100>120");
        Check("rango con to", P("s 100 to 120"), "scale:set:100>120");
        Check("rango TO mayúsculas", P("S 100 TO 120"), "scale:set:100>120");
        Check("rango pegado", P("s100>120"), "scale:set:100>120");
        Check("rango con negativos", P("r -5 > 5"), "rotation:set:-5>5");
        Check("varios rangos y un fijo", P("s 100 > 120 r 0 to 3 o 50"), "scale:set:100>120 rotation:set:0>3 opacity:set:50");
        Check("desde el actual con to", P("s to 120"), "scale:set:actual>120");
        Check("desde el actual con >", P("s > 120"), "scale:set:actual>120");
        Check("desde el actual pegado", P("s>120"), "scale:set:actual>120");
        Check("desde el actual combinado", P("s to 120 r 0 > 3 o to 0"), "scale:set:actual>120 rotation:set:0>3 opacity:set:actual>0");
        Check("desde el actual relativo", P("s += to 120"), "error");
        Check("solo to", P("s to"), "busqueda");
        Check("descripción", CommandParser.Describe(new CommandParser(CommandParser.DefaultAliases).Parse("s to 120").Changes), "Escala de su valor actual a 120 en todo el clip");
        Check("rango incompleto >", P("s 100 >"), "error");
        Check("rango incompleto to", P("s 100 to"), "error");
        Check("rango relativo", P("s += 10 > 20"), "error");
        Check("rango de escala negativo", P("s 100 > -5"), "error");
        Check("ayuda de atajos", new CommandParser(CommandParser.DefaultAliases).Shortcuts(),
            "s escala   ·   o opacidad   ·   v volumen   ·   r rotación   ·   x posición x   ·   y posición y");
        var cmd = new CommandParser(CommandParser.DefaultAliases);
        Check("comando fit", cmd.Parse(" FIT ").Command, "fit");
        Check("comando fill", cmd.Parse("fill").Command, "fill");
        Check("comando gap", cmd.Parse("gap").Command, "gap");
        Check("fit con más texto no es comando", cmd.Parse("fit 2").Command, null);
        Check("efecto", P("gaussian blur"), "busqueda");
        Check("solo clave", P("s"), "busqueda");
        Check("vacío", P(""), "busqueda");
        Check("número mal formado", P("s 1.2.3"), "busqueda");

        var effects = new[] { "Gaussian Blur", "Directional Blur", "Lumetri Color", "Desenfoque gaussiano", "Corrección gamma" }
            .Select(n => new Effect { kind = "video", id = n, name = n }).ToList();
        Func<string, string> find = q => EffectSearch.Find(effects, q, 8).Select(e => e.name).FirstOrDefault();
        Check("prefijo", find("gau"), "Gaussian Blur");
        Check("iniciales", find("gb"), "Gaussian Blur");
        Check("palabras sueltas", find("blur dir"), "Directional Blur");
        Check("sin acentos", find("correccion"), "Corrección gamma");
        Check("sin coincidencia", find("zzz"), null);

        EffectTests();
        ServerTest();
        WatchTests();
        AnimationTests();
        HistoryTests();
        Console.WriteLine(failed == 0 ? "TODO OK" : failed + " fallo(s)");
        return failed;
    }

    static string E(string text, int selected = 0)
    {
        var ps = new List<EffectParam> {
            new EffectParam { index = 0, name = "Blurriness", value = 0, kind = "number" },
            new EffectParam { index = 1, name = "Blur Dimensions", value = 1, kind = "number" },
            new EffectParam { index = 2, name = "Repeat Edge Pixels", value = 0, kind = "bool" },
            new EffectParam { index = 4, name = "Center", value = null, kind = "other" },
            new EffectParam { index = 5, name = "Tolerance", value = 10, kind = "number" },
        };
        var r = EffectCommand.Parse(text, ps, selected);
        if (r.Error != null) return "error";
        if (r.Pending != null) return "pendiente:" + r.Pending;
        return string.Join(" ", r.Values.Select(v => v.index + "=" + v.v + (v.to == null ? "" : ">" + v.to)));
    }

    // "p:inicio>fin:repetición:cuadros" de cada cambio, o "error".
    static string L(string text)
    {
        var r = new CommandParser(CommandParser.DefaultAliases).Parse(text);
        if (r.Error != null) return "error";
        if (!r.Ok) return "busqueda";
        return string.Join(" ", r.Changes.Select(c => c.p + ":" + (c.v == null ? "actual" : c.v.ToString()) + (c.to == null ? "" : ">" + c.to) + (c.rep == null ? "" : ":" + c.rep + ":" + c.every)));
    }

    static string C(string text)
    {
        var r = new CommandParser(CommandParser.DefaultAliases).Parse(text);
        return r.Error != null ? "error" : r.Command == null ? "nada" : (r.Command + " " + r.Side + " " + r.Amount).Replace("  ", " ");
    }

    static void AnimationTests()
    {
        Check("pong", L("s 50 > 100 pong 15"), "scale:50>100:pong:15");
        Check("loop con to", L("s 50 to 100 loop 20"), "scale:50>100:loop:20");
        Check("pong sin número", L("s 50 > 100 pong"), "scale:50>100:pong:15");
        Check("pong pegado y en mayúsculas", L("S50>100 PONG20"), "scale:50>100:pong:20");
        Check("pong desde el actual", L("s > 110 pong 15"), "scale:actual>110:pong:15");
        Check("loop para todo lo anterior", L("r 0 to 15 s 50 to 20 o to 0 loop 20"), "rotation:0>15:loop:20 scale:50>20:loop:20 opacity:actual>0:loop:20");
        Check("cada uno con la suya", L("r 0 to 15 loop 20 s 50 to 20 pong 10"), "rotation:0>15:loop:20 scale:50>20:pong:10");
        Check("lo de después no se repite", L("r 0 to 15 loop 20 s 50 to 20"), "rotation:0>15:loop:20 scale:50>20");
        Check("un valor fijo sigue fijo", L("o 50 s 50 to 100 pong 15"), "opacity:50 scale:50>100:pong:15");
        Check("pong sin rango", L("s 100 pong 15"), "error");
        Check("loop repetido", L("s 1 > 2 loop 5 loop 6"), "error");
        Check("loop de 0 cuadros", L("s 1 > 2 loop 0"), "error");
        Check("loop solo busca efectos", L("loop 5"), "busqueda");
        var parser = new CommandParser(CommandParser.DefaultAliases);
        Check("describe pong", CommandParser.Describe(parser.Parse("s 50 > 100 pong 15").Changes), "Escala 50 ↔ 100, cada 15 cuadros");
        Check("describe loop", CommandParser.Describe(parser.Parse("r > 15 loop 20").Changes), "Rotación actual → 15°, se repite cada 20 cuadros");

        Check("fade", C("fade"), "fade both 10");
        Check("fade 20", C("Fade 20"), "fade both 20");
        Check("fade in", C("fade in"), "fade in 10");
        Check("fade out 5", C("fade out 5"), "fade out 5");
        Check("fade 0", C("fade 0"), "error");
        Check("pop", C("pop"), "pop 10");
        Check("pop 15", C("pop 15"), "pop 15");
        Check("shake", C("shake"), "shake 10");
        Check("shake 500", C("shake 500"), "error");
        Check("popcorn no es pop", C("popcorn"), "nada");
        foreach (var t in new[] { "fade in 5", "pop", "shake", "fit", "gap" })
            Check("describe " + t, CommandParser.DescribeCommand(parser.Parse(t)).Length > 10, true);

        var blur = new EffectParam { kind = "number", value = 0.3 };
        Check("flecha suma", EffectCommand.Nudge(blur, 1, 1), 1.3);
        Check("flecha con decimales no arrastra error", EffectCommand.Nudge(blur, -1, 0.1), 0.2);
        Check("flecha en casilla", EffectCommand.Nudge(new EffectParam { kind = "bool", value = 0 }, 1, 10), 1.0);
    }

    static void HistoryTests()
    {
        var h = new CommandHistory();
        Check("historial vacío", h.Older(), null);
        h.Add("s 100"); h.Add("fill"); h.Add("s 100"); h.Add("gap");
        Check("historial: último", h.Older(), "gap");
        Check("historial: sin repetidos", h.Older() + "," + h.Older(), "s 100,fill");
        Check("historial: se queda en el más antiguo", h.Older(), "fill");
        Check("historial: más reciente", h.Newer() + "," + h.Newer(), "s 100,gap");
        Check("historial: al final queda vacío", h.Newer() + h.Browsing, "False");
    }

    static void WatchTests()
    {
        var w = new PremiereWatch();
        Check("cierre: espera si Premiere aún no se abrió", w.Closed(false, false, false), false);
        Check("cierre: arrancando sin ventana", w.Closed(true, false, false), false);
        Check("cierre: Premiere abierto", w.Closed(true, true, true), false);
        Check("cierre: sin ventana pero conectado", w.Closed(true, false, true), false);
        Check("cierre: el proceso terminó", w.Closed(false, false, false), true);

        w = new PremiereWatch();
        w.Closed(true, true, true);
        for (int i = 1; i < PremiereWatch.MaxMisses; i++) Check("cierre: proceso colgado, espera " + i, w.Closed(true, false, false), false);
        Check("cierre: proceso colgado, se cierra", w.Closed(true, false, false), true);

        w = new PremiereWatch();
        w.Closed(true, true, true);
        w.Closed(true, false, false);
        w.Closed(true, true, false);
        for (int i = 1; i < PremiereWatch.MaxMisses; i++) Check("cierre: la ventana reinicia la cuenta " + i, w.Closed(true, false, false), false);
    }

    static void EffectTests()
    {
        Check("efecto: número solo va al marcado", E("30"), "0=30");
        Check("efecto: número al marcado 2", E("1", 2), "2=1");
        Check("efecto: por nombre", E("blurriness 30"), "0=30");
        Check("efecto: prefijo", E("blur 30"), "0=30");
        Check("efecto: palabra", E("dim 2"), "1=2");
        Check("efecto: varias palabras", E("blur dim 3"), "1=3");
        Check("efecto: varios", E("blur 30 rep 1"), "0=30 2=1");
        Check("efecto: casilla normaliza", E("rep 5"), "2=1");
        Check("efecto: rango", E("blur 0 > 30"), "0=0>30");
        Check("efecto: rango con to", E("blur 0 to 30"), "0=0>30");
        Check("efecto: desde el valor por defecto", E("blur to 30"), "0=0>30");
        Check("efecto: to al marcado", E("to 50"), "0=0>50");
        Check("efecto: parámetro que empieza por to", E("tol 5"), "5=5");
        Check("efecto: casilla no se anima", E("rep 0 > 1"), "error");
        Check("efecto: no editable", E("center 5"), "error");
        Check("efecto: desconocido", E("zzz 5"), "error");
        Check("efecto: nombre sin valor", E("blur"), "pendiente:Blurriness: escribe un valor");
        Check("efecto: vacío", E(""), "");
        var shown = HiddenParams.Filter(new[] {
            new EffectParam { name = "Error occurred" }, new EffectParam { name = "Seed" }, new EffectParam { name = " controls " },
            new EffectParam { name = "Amount" }, new EffectParam { name = "Sequence Width" } }, HiddenParams.Default + "# comentario\nAmount\n");
        Check("oculta parámetros internos y los añadidos", string.Join(",", shown.Select(p => p.name)), "Seed");
        Check("efecto: el último gana", E("blur 10 blur 20"), "0=20");
    }

    static void ServerTest()
    {
        const int port = 47899;
        var server = new PluginServer(port, s => { });
        var got = new ManualResetEvent(false);
        PluginMessage message = null;
        server.Received += m => { message = m; got.Set(); };
        server.Start();

        Check("sin cliente, Send devuelve false", server.Send(new { type = "x" }).Result, false);

        using (var ws = new ClientWebSocket())
        {
            ws.ConnectAsync(new Uri("ws://localhost:" + port), CancellationToken.None).Wait(5000);
            string big = new string('a', 100000);
            var bytes = Encoding.UTF8.GetBytes("{\"type\":\"effects\",\"text\":\"" + big + "\",\"effects\":[{\"kind\":\"video\",\"id\":\"i\",\"name\":\"Ñ\"}]}");
            ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None).Wait(5000);
            Check("recibe mensaje largo", got.WaitOne(5000) && message.text.Length == 100000 && message.effects[0].name == "Ñ", true);

            var sent = server.Send(new { type = "params", id = 1, changes = new List<Change> { new Change { p = "scale", op = "set", v = 99.5 } } }).Result;
            var buffer = new byte[4096];
            var r = ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None).Result;
            Check("envía JSON", sent ? Encoding.UTF8.GetString(buffer, 0, r.Count) : null,
                "{\"type\":\"params\",\"id\":1,\"changes\":[{\"p\":\"scale\",\"op\":\"set\",\"v\":99.5,\"to\":null,\"rep\":null,\"every\":0}]}");
        }

        using (var web = new ClientWebSocket())
        {
            web.Options.SetRequestHeader("Origin", "https://example.com");
            bool rejected = false;
            try { web.ConnectAsync(new Uri("ws://localhost:" + port), CancellationToken.None).Wait(5000); }
            catch (Exception) { rejected = true; }
            Check("rechaza páginas web", rejected, true);
        }
        server.Stop();
    }
}
