// Genera el icono de CoolConsole: un gato morado con lentes de sol, en pixel art.
// Uso: Icono.exe <carpeta del proyecto>  ->  app\icono.ico, app\icono-256.png y plugin\icons\*.png
// Para cambiar el dibujo, edita la cuadrícula (cada letra es un píxel; la leyenda está en Palette).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

static class Icono
{
    static readonly string[] Cat =
    {
        "..K..........K..",
        ".KPK........KPK.",
        ".KNPK......KPNK.",
        "KPNPPKKKKKKPPNPK",
        "KPPLPPPPPPPPPPPK",
        "KPLPPPPPPPPPPPPK",
        "KSSSSSSSSSSSSSSK",
        "KSWSSSSPPSWSSSSK",
        "KSSWSSSPPSSWSSSK",
        "KPSSSSPPPPSSSSPK",
        "KPPPPPPNNPPPPPPK",
        "KPPPPKPKKPKPPPPK",
        "KDPPPPKPPKPPPPDK",
        ".KDPPPPPPPPPPDK.",
        "..KDDDDDDDDDDK..",
        "...KKKKKKKKKK...",
    };

    static readonly Dictionary<char, Color> Palette = new Dictionary<char, Color>
    {
        { '.', Color.Transparent },
        { 'K', Color.FromArgb(0x1A, 0x10, 0x24) }, // contorno
        { 'P', Color.FromArgb(0x8A, 0x4F, 0xFF) }, // morado
        { 'L', Color.FromArgb(0xC4, 0xA2, 0xFF) }, // brillo
        { 'D', Color.FromArgb(0x5B, 0x2B, 0xB5) }, // sombra
        { 'S', Color.FromArgb(0x0B, 0x0B, 0x10) }, // lentes
        { 'W', Color.White },                      // reflejo
        { 'N', Color.FromArgb(0xFF, 0x7A, 0xB8) }, // nariz y orejas
    };

    // Amplía sin suavizar (cada píxel se vuelve un bloque) y centra en el lienzo.
    static Bitmap Render(int size)
    {
        int grid = Cat.Length;
        int scale = Math.Max(1, size / grid);
        int offset = (size - grid * scale) / 2;
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            for (int y = 0; y < grid; y++)
                for (int x = 0; x < grid; x++)
                {
                    var c = Palette[Cat[y][x]];
                    if (c.A == 0) continue;
                    using (var b = new SolidBrush(c)) g.FillRectangle(b, offset + x * scale, offset + y * scale, scale, scale);
                }
        }
        return bmp;
    }

    // Entrada de icono en formato DIB (compatible con todos los lectores de .ico).
    static byte[] Dib(Bitmap bmp)
    {
        int n = bmp.Width;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = n - 1; y >= 0; y--)
                for (int x = 0; x < n; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                }
            int maskRow = ((n + 31) / 32) * 4;
            w.Write(new byte[maskRow * n]);
            return ms.ToArray();
        }
    }

    static byte[] Png(Bitmap bmp)
    {
        using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
    }

    static void Main(string[] args)
    {
        string root = args.Length > 0 ? args[0] : ".";
        foreach (var row in Cat) if (row.Length != Cat.Length) throw new Exception("Fila con ancho distinto: " + row);

        // Solo múltiplos de 16, para que los píxeles queden nítidos.
        var sizes = new[] { 16, 32, 48, 64, 256 };
        var images = new List<byte[]>();
        foreach (int size in sizes)
            using (var bmp = Render(size)) images.Add(size == 256 ? Png(bmp) : Dib(bmp));

        using (var f = File.Create(Path.Combine(root, "app", "icono.ico")))
        using (var w = new BinaryWriter(f))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] % 256)); w.Write((byte)(sizes[i] % 256)); w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32); w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var data in images) w.Write(data);
        }

        string icons = Path.Combine(root, "plugin", "icons");
        Directory.CreateDirectory(icons);
        var pngs = new Dictionary<string, int> { { "panel.png", 23 }, { "panel@2x.png", 46 }, { "plugin.png", 48 }, { "plugin@2x.png", 96 } };
        foreach (var p in pngs)
            using (var bmp = Render(p.Value)) bmp.Save(Path.Combine(icons, p.Key), ImageFormat.Png);
        using (var bmp = Render(256)) bmp.Save(Path.Combine(root, "app", "icono-256.png"), ImageFormat.Png);
        Console.WriteLine("Iconos generados");
    }
}
