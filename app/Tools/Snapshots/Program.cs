// Draws six moments of every effect at its starting settings, to judge them by eye. Never touches the keyboard.
// dotnet run --project Tools/Snapshots -- <folder> [seconds between pictures, default 0.4] [effect ids, separated by commas]
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using Rt75;

const int Unit = 14, Pictures = 6, PerPage = 12, Wide = 16 * Unit + 10, High = 110;
if (args.Length == 0)
{
    Console.WriteLine("Give a folder for the pictures.");
    return 1;
}
Directory.CreateDirectory(args[0]);
double gap = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 0.4;
string[]? only = args.Length > 2 ? args[2].Split(',') : null;
var effects = Effects.All.Select(make => make()).Where(e => only is null || only.Contains(e.Id)).ToList();

int page = 0;
foreach (var part in effects.Chunk(PerPage))
{
    using var sheet = new Bitmap(Wide * Pictures + 10, High * part.Length);
    using var g = Graphics.FromImage(sheet);
    using var font = new Font("Segoe UI", 9);
    g.Clear(Color.FromArgb(40, 40, 44));
    for (int row = 0; row < part.Length; row++)
    {
        var stack = new LayerStack();
        stack.Layers.Add(new(part[row]));
        var shown = new Rgb[Keys.All.Length];
        g.DrawString(part[row].Name, font, Brushes.White, 4, row * High);
        for (int f = 0; f < 240; f++)       // four seconds to get going, with a key press every half second
        {
            if (f % 30 == 0)
                stack.KeyPressed(f % Keys.All.Length);
            stack.Render(1 / 60.0, shown);
        }
        for (int n = 0; n < Pictures; n++)
        {
            for (int i = 0; i < shown.Length; i++)
            {
                var key = Keys.All[i];
                using var brush = new SolidBrush(Color.FromArgb(shown[i].R, shown[i].G, shown[i].B));
                g.FillRectangle(brush, (float)(6 + n * Wide + key.X * Unit), (float)(row * High + 18 + key.Y * Unit), (float)(key.Width * Unit - 1.5), Unit - 1.5f);
            }
            for (int f = 0; f < gap * 60; f++)
                stack.Render(1 / 60.0, shown);
        }
    }
    string file = Path.Combine(args[0], $"effects-{++page}.png");
    sheet.Save(file, ImageFormat.Png);
    Console.WriteLine(file);
}
return 0;
