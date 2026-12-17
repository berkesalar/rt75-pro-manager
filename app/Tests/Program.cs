// Run with: dotnet run --project app/Tests     Never touches the real keyboard.
using System.Numerics;
using System.Text;
using Rt75;

int failed = 0;
void Check(string what, bool ok, object? got = null)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(got is null ? "" : $"  ({got})")}");
    if (!ok)
        failed++;
}
int KeyNamed(string name) => Array.FindIndex(Keys.All, k => k.Name == name);

// ---- Keys ----
Check("81 keys in the firmware's order", Keys.All.Length == 81 && Keys.All.Zip(Keys.All.Skip(1)).All(p => p.First.Row * 16 + p.First.Col < p.Second.Row * 16 + p.Second.Col));
Check("only Fn reports nothing to Windows", Keys.All.Single(k => k.ScanCode == 0).Name == "Fn");
Check("scan codes", Keys.All[Keys.FromScanCode(0x1E)].Name == "A" && Keys.All[Keys.FromScanCode(0xE048)].Name == "Up" && Keys.FromScanCode(0xE02A) == -1 && Keys.FromScanCode(0) == -1);

// ---- Colour conversion ----
int worst = 0;
var random = new Random(1);
for (int i = 0; i < 200_000; i++)
{
    var c = new Rgb((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
    var (h, s, v) = KeyboardColour.FromRgb(c);
    var back = KeyboardColour.ToRgb(h, s, v);
    worst = Math.Max(worst, Math.Max(Math.Abs(back.R - c.R), Math.Max(Math.Abs(back.G - c.G), Math.Abs(back.B - c.B))));
}
Check("colours off by at most 4 of 255", worst <= 4, worst);
foreach (string text in new[] { "#08FF00", "#FF07D6", "#FF0066", "#00FFEA", "#FF00DD", "#00E9FF", "#6E06FF", "#FFFFFF", "#000000", "#808080" })
{
    var (h, s, v) = KeyboardColour.FromRgb(Rgb.Parse(text));
    Console.WriteLine($"       {text} -> {KeyboardColour.ToRgb(h, s, v)}");
}

// ---- Blending ----
var red = new Vector4(1, 0, 0, 1);
var blue = new Vector4(0, 0, 1, 1);
Check("transparent shows what is below", Layer.Mix(blue, red with { W = 0 }, Blend.Normal, 1) == blue);
Check("opaque covers what is below", Layer.Mix(blue, red, Blend.Normal, 1) == red);
Check("half opacity mixes", Layer.Mix(blue, red, Blend.Normal, 0.5f) == new Vector4(0.5f, 0, 0.5f, 1));
Check("two transparent colours", Vector4.Distance(Layer.Over(blue with { W = 0.5f }, red with { W = 0.5f }), new(2 / 3f, 0, 1 / 3f, 0.75f)) < 1e-5);

// ---- Effects ----
var picture = new Vector4[81];
var ripple = new Ripple();
ripple.Render(0.01, picture);
Check("no press, no ripple", picture.All(p => p.W == 0));
int g = KeyNamed("G");
ripple.KeyPressed(g);
var reached = new double[81];
Array.Fill(reached, -1);
double time = 0;
for (int f = 0; f < 120; f++, time += 1 / 60.0)
{
    Array.Clear(picture);
    ripple.Render(1 / 60.0, picture);
    for (int i = 0; i < 81; i++)
        if (picture[i].W > 0.01 && reached[i] < 0)
            reached[i] = time;
}
Check("ripple starts at the key", reached[g] == 0);
Check("ripple moves outwards", reached[KeyNamed("H")] <= reached[KeyNamed("K")] && reached[KeyNamed("K")] < reached[KeyNamed("Enter")], $"K {reached[KeyNamed("K")]:0.00} s, Enter {reached[KeyNamed("Enter")]:0.00} s");
Check("ripple ends", picture.All(p => p.W == 0));
for (int i = 0; i < 500; i++)
    ripple.KeyPressed(i % 81);
Array.Clear(picture);
ripple.Render(0, picture);
Check("many presses stay within range", picture.All(p => p.W is >= 0 and <= 1));

var rain = new Rain(new Random(3));
var litOften = new int[81];
double most = 0;
for (int f = 0; f < 36_000; f++)
{
    Array.Clear(picture);
    rain.Render(1 / 60.0, picture);
    for (int i = 0; i < 81; i++)
    {
        most = Math.Max(most, picture[i].W);
        if (picture[i].W > 0)
            litOften[i]++;
    }
}
Check("rain reaches every key", litOften.All(n => n > 0));
Check("rain leaves keys dark in between", litOften.All(n => n < 36_000 * 0.6), $"most: {Keys.All[Array.IndexOf(litOften, litOften.Max())].Name} {litOften.Max() / 360.0:0}%, least: {Keys.All[Array.IndexOf(litOften, litOften.Min())].Name} {litOften.Min() / 360.0:0}%");
Check("rain drops become solid", most > 0.99);

// ---- Every effect, at its defaults and at both ends of every setting ----
var every = Effects.All.Select(make => make()).ToList();
Check("47 effects with their own names", every.Count == 47 && every.Select(e => e.Id).Distinct().Count() == 47 && every.Select(e => e.Name).Distinct().Count() == 47, every.Count);
Check("settings have their own names", every.All(e => e.Settings.Select(s => s.Id).Distinct().Count() == e.Settings.Count && e.Settings.Select(s => s.Label).Distinct().Count() == e.Settings.Count));
Check("number settings start within their range, on a step", every.SelectMany(e => e.Settings).OfType<NumberSetting>().All(n => { double v = n.Value; n.Value = v; return v >= n.Min && v <= n.Max && Math.Abs(n.Value - v) < 1e-9; }));

string Trouble(Effect effect, int pictures, double seconds, out bool moved, out bool lit)
{
    moved = lit = false;
    var now = new Vector4[81];
    var start = new Vector4[81];
    for (int f = 0; f < pictures; f++)
    {
        Array.Clear(now);
        if (f % 20 == 0)
            effect.KeyPressed(f % 81);
        effect.Render(seconds, now);
        if (f == 0)
            now.CopyTo(start, 0);
        for (int i = 0; i < 81; i++)
        {
            var p = now[i];
            if (!(p.X is >= 0 and <= 1.0001f && p.Y is >= 0 and <= 1.0001f && p.Z is >= 0 and <= 1.0001f && p.W is >= 0 and <= 1.0001f))
                return $"{Keys.All[i].Name} = {p} in picture {f}";
            moved |= Vector4.Distance(p, start[i]) > 0.05;
            lit |= p.W > 0.5;
        }
    }
    return "";
}
var bad1 = new List<string>();
foreach (var make in Effects.All)
{
    var effect = make();
    string trouble = Trouble(effect, 1200, 1 / 60.0, out bool moved, out bool lit);
    if (trouble != "" || !lit || !moved && effect is not Solid)
        bad1.Add($"{effect.Name}: {trouble} moved={moved} lit={lit}");
    for (int s = 0; s < effect.Settings.Count; s++)
        for (int option = 0; option < (effect.Settings[s] as ChoiceSetting)?.Options.Count || option < 2; option++)
        {
            var changed = make();
            switch (changed.Settings[s])
            {
                case NumberSetting n: n.Value = option == 0 ? n.Min : n.Max; break;
                case ChoiceSetting c: c.Value = option; break;
                case SwitchSetting w: w.Value = option == 0; break;
                case ColoursSetting c: c.Colours = option == 0 ? [new(0, 0, 0)] : [.. Enumerable.Repeat(new Rgb(255, 255, 255), c.Most)]; break;
            }
            trouble = Trouble(changed, 600, option == 0 ? 1 / 60.0 : 0.25, out _, out _);      // also with long gaps between pictures
            if (trouble == "")      // and changed while running
            {
                switch (effect.Settings[s])
                {
                    case NumberSetting n: n.Value = option == 0 ? n.Min : n.Max; break;
                    case ChoiceSetting c: c.Value = option; break;
                    case SwitchSetting w: w.Value = option == 0; break;
                    case ColoursSetting c: c.Colours = [new(9, 9, 9)]; break;
                }
                trouble = Trouble(effect, 60, 1 / 60.0, out _, out _);
            }
            if (trouble != "")
                bad1.Add($"{effect.Name}, {effect.Settings[s].Label}, {option}: {trouble}");
        }
}
Check("every effect runs, moves, lights keys and stays within range", bad1.Count == 0, bad1.Count == 0 ? null : "\n     " + string.Join("\n     ", bad1.Take(30)));

foreach (var effect in every)       // change everything, save, load, compare
    foreach (var s in effect.Settings)
        switch (s)
        {
            case NumberSetting n: n.Value = n.Value == n.Max ? n.Min : n.Value + n.Step; break;
            case ChoiceSetting c: c.Value = c.Options.Count - 1; break;
            case SwitchSetting w: w.Value = !w.Value; break;
            case ColoursSetting c: c.Colours = [new(1, 2, 3)]; break;
        }
string allText = PresetFile.Write(every.Select(e => new Layer(e)));
Check("settings of every effect survive saving", PresetFile.Write(PresetFile.Read(allText)) == allText && allText != PresetFile.Write(Effects.All.Select(m => new Layer(m()))));

// ---- Presets ----
var layers = LayerStack.Default();
layers[0].Opacity = 0.4;
layers[1].Blend = Blend.Screen;
layers[1].Enabled = false;
((NumberSetting)layers[0].Effect.Settings[1]).Value = 7.5;
layers[1].Only = [.. Keys.All.Select(k => k.Row == 2)];
string text1 = PresetFile.Write(layers);
var again = PresetFile.Read(text1);
Check("presets survive saving", PresetFile.Write(again) == text1 && again[0].Opacity == 0.4 && again[0].Only is null && again[1].Only!.SequenceEqual(layers[1].Only!) && ((NumberSetting)again[0].Effect.Settings[1]).Value == 7.5);
foreach (string bad in new[] { "", "{}", "[]", "null", "{\"version\":1,\"layers\":[{\"effect\":\"solid\",\"keys\":[81]}]}", "{\"version\":1}", "{\"version\":1,\"layers\":[{\"effect\":\"nope\"}]}", "{\"version\":1,\"layers\":[{\"effect\":\"solid\",\"settings\":{\"colour\":[\"red\"]}}]}" })
{
    bool refused = false;
    try { PresetFile.Read(bad); } catch (InvalidDataException) { refused = true; }
    Check($"damaged file refused: {bad}", refused);
}

var masked = new LayerStack();
masked.Layers.Add(new(new Solid()) { Only = [.. Keys.All.Select(k => k.Name == "A")] });
var shown = new Rgb[81];
masked.Render(0, shown);
Check("a layer shows only on its keys", shown[KeyNamed("A")].B == 255 && shown.Count(c => c != default) == 1);

string folder = Path.Combine(Path.GetTempPath(), "rt75-test-" + Guid.NewGuid());
Directory.CreateDirectory(folder);
try
{
    var store = new LayerStore(folder);
    Check("a new folder is empty", store.Load() is null && store.PresetNames.Count == 0 && !store.IsSaved(layers));
    store.Save(layers);
    Check("current layers come back", PresetFile.Write(store.Load()!) == text1 && !store.IsSaved(layers));
    store.SavePreset(" Night ", layers);
    store.SavePreset("day", LayerStack.Default());
    Check("presets are listed and recognised", store.PresetNames.SequenceEqual(["day", "Night"]) && store.IsSaved(layers) && store.PresetExists("night"));
    Check("a preset comes back", PresetFile.Write(store.LoadPreset("Night")) == text1);
    store.DeletePreset("Night");
    Check("a preset can be deleted", store.PresetNames.SequenceEqual(["day"]));
    Check("bad names refused", new[] { "", "  ", "..", "a/b", "..\\x", "a:b", "a?" }.All(n => LayerStore.NameProblem(n) is not null) && LayerStore.NameProblem("Purple rain 2") is null);
    File.WriteAllText(Path.Combine(folder, "layers.json"), "broken");
    bool told = false;
    try { store.Load(); } catch (InvalidDataException) { told = true; }
    Check("a damaged file is reported and kept", told && Directory.GetFiles(folder, "layers-unreadable-*").Length == 1);
}
finally { Directory.Delete(folder, true); }

// ---- Talking to a pretend keyboard ----
var fake = new FakeKeyboard();
using (var link = new LiveColours(fake))
{
    Check("connecting changes nothing", !fake.Direct);
    Check("firmware v1 does not claim a working polling rate", !link.PollingRateWorks);
    link.TakeControl();
    Check("takes control", fake.Direct && link.InControl);
    var rows = Enumerable.Range(0, 81).Select(i => new Rgb((byte)(i * 3), 0, 0)).ToArray();
    link.Show(rows);
    Check("whole picture arrives in 9 messages", fake.Pictures == 9 && fake.Lights.SequenceEqual(rows));
    link.Show(rows);
    Check("unchanged picture is not sent", fake.Pictures == 9);
    rows[80] = new(1, 2, 3);
    link.Show(rows);
    Check("one change, one message", fake.Pictures == 10);
    fake.Noise = true;
    rows[0] = new(255, 255, 255);
    link.Show(rows);
    Check("replies meant for others are skipped", fake.Lights[0] == rows[0]);
    fake.Noise = false;
    fake.Direct = false;
    Check("notices an effect chosen on the keyboard", !link.InControl);
}
using (var newer = new LiveColours(new FakeKeyboard { Features = 1 }))
    Check("firmware v3 does", newer.PollingRateWorks);
bool wrong = false;
try { _ = new LiveColours(new FakeKeyboard { Name = "SOMEBODY" }); } catch (KeyboardException) { wrong = true; }
Check("other firmware refused", wrong);

// ---- The player: losing and finding the keyboard ----
var stack = new LayerStack();
stack.Layers.Add(new(new Solid()));
var first = new FakeKeyboard();
FakeKeyboard? plugged = null;
using (var player = new Player(stack, () => plugged))
{
    Thread.Sleep(300);
    Check("searches without a keyboard", player.State == LinkState.Searching);
    plugged = first;
    Thread.Sleep(4500);
    Check("finds it and streams about 60 pictures a second", player.State == LinkState.Streaming && player.PerSecond is >= 55 and <= 62, player.PerSecond);
    Check("shows the solid colour", first.Lights.All(c => c == first.Lights[0]) && first.Lights[0].B > 250);
    player.Rate = 25;
    Thread.Sleep(2200);
    Check("follows a chosen rate", player.PerSecond is >= 23 and <= 26, player.PerSecond);
    player.Rate = 500;
    Thread.Sleep(2200);
    Check("never more than the keyboard can show", player.Rate == Player.Most && player.PerSecond is >= 68 and <= 76, player.PerSecond);
    player.Rate = 1;
    Check("never fewer than 10", player.Rate == Player.Fewest);
    player.Rate = Player.Usual;
    Thread.Sleep(1200);
    first.Direct = false;
    Thread.Sleep(1300);
    Check("leaves an effect chosen with Fn alone", player.State == LinkState.KeyboardEffect && !first.Direct);
    player.TakeControl();
    Thread.Sleep(200);
    Check("takes the lights back when asked", player.State == LinkState.Streaming && first.Direct);
    player.Paused = true;
    Thread.Sleep(200);
    int before = first.Messages;
    Thread.Sleep(500);
    Check("pause sends nothing", player.State == LinkState.Paused && first.Messages == before);
    player.Paused = false;
    Thread.Sleep(200);
    first.Unplugged = true;
    plugged = null;
    Thread.Sleep(1300);
    Check("notices unplugging", player.State == LinkState.Problem);
    var second = plugged = new FakeKeyboard();
    Thread.Sleep(3000);
    Check("reconnects by itself", player.State == LinkState.Streaming && second.Direct);
}

// ---- Settings saved in the keyboard ----
Check("polling rates match the firmware (8000 Hz divided by 2 to the power of the number)", KeyboardSettings.PollingRates.Select((r, i) => r == 8000 >> i).All(ok => ok) && KeyboardSettings.PollingRates.Count == 7);
var board = new FakeSettings();
using (var settings = new KeyboardSettings(board))
{
    Check("opening and reading change nothing", settings.PollingRate == 8000 && board.Writes == 0);
    bool every7 = true;
    foreach (int rate in KeyboardSettings.PollingRates.Reverse())
    {
        settings.SetPollingRate(rate);
        every7 &= settings.PollingRate == rate && 8000 >> board.Rate == rate;
    }
    Check("every polling rate can be set and read back", every7 && board.Writes == 7, board.Writes);
    settings.SetPollingRate(8000);
    Check("a rate that is already set is not saved again", board.Writes == 7);
    bool refused = false;
    try { settings.SetPollingRate(3000); } catch (ArgumentOutOfRangeException) { refused = true; }
    Check("an impossible rate is refused", refused && board.Writes == 7);
    board.Rate = 9;
    Check("an unknown rate is reported as unknown", settings.PollingRate is null);
    settings.SetPollingRate(1000);
    Check("and can be replaced", settings.PollingRate == 1000 && board.Rate == 3);
    board.Busy = 2;
    Check("waits for a busy keyboard instead of believing its echo", settings.PollingRate == 1000);
    board.Stubborn = true;
    bool told = false;
    try { settings.SetPollingRate(500); } catch (KeyboardException) { told = true; }
    Check("a rate that did not arrive is reported", told && board.Rate == 3);
    board.Busy = 99;
    told = false;
    try { _ = settings.PollingRate; } catch (KeyboardException) { told = true; }
    Check("a silent keyboard is reported", told);
}
foreach (var other in new[] { new FakeSettings { Device = 2445 }, new FakeSettings { Version = 0x0512 } })
{
    bool refused = false;
    try { _ = new KeyboardSettings(other); } catch (KeyboardException) { refused = true; }
    Check($"device {other.Device}, firmware {other.Version:X4} refused", refused && other.Writes == 0);
}

// ---- SOCD groups ----
Check("every key has a switch number of its own", Keys.All.Select(k => k.Slot).Distinct().Count() == 81 && Keys.All.All(k => k.Slot is >= 0 and < 126));
var pair = new SocdProfile { Groups = { new() { Colour = new(255, 0, 0), Keys = { KeyNamed("S"), KeyNamed("F") } } } };
// The same bytes as in analysis/emulator/test_flash.py, which the real firmware accepts in the emulator
Check("groups are written the way the firmware reads them", Convert.ToHexString(pair.ToBytes()[..16]) == "5343443101000700" + "0102FF00000F1B00" && pair.ToBytes()[16..].All(b => b == 0));
board = new FakeSettings();
using (var settings = new KeyboardSettings(board))
{
    Check("firmware without SOCD groups is noticed", settings.ReadSocd() is null && board.Writes == 0);
    board.Groups = new() { Active = 2 };
    var read = settings.ReadSocd();
    Check("no groups yet", read is { Active: 2 } r && r.Profiles.Length == 4 && r.Profiles.All(p => p.On && p.Groups.Count == 0));
    settings.SaveSocd(pair, 1);
    read = settings.ReadSocd();
    Check("saved for one profile", board.Groups.Saves == 1 && read!.Value.Profiles.Select(p => p.Groups.Count).SequenceEqual([0, 1, 0, 0]));
    var got = read!.Value.Profiles[1].Groups[0];
    Check("and read back the same", got.Rule == SocdRule.LastPressed && got.Colour == new Rgb(255, 0, 0) && got.Keys.SequenceEqual(pair.Groups[0].Keys));
    settings.SaveSocd(pair, null);
    Check("saved for all profiles in one go", board.Groups.Saves == 2 && board.Groups.Saved.All(s => s.SequenceEqual(pair.ToBytes())));
    var fullest = new SocdProfile { On = false };
    for (int i = 0; i < 80; i += 2)
        fullest.Groups.Add(new() { Rule = (SocdRule)(1 + i / 2 % 5), Colour = new((byte)i, 1, 2), Keys = { i + 1, i } });
    settings.SaveSocd(fullest, 3);
    Check("40 groups with every rule, switched off", settings.ReadSocd()!.Value.Profiles[3] is var big && !big.On && big.ToBytes().SequenceEqual(fullest.ToBytes()) && big.Groups.Count == 40);
    var all = new SocdProfile { Groups = { new() { Rule = SocdRule.Priority, Keys = [.. Enumerable.Range(0, 81)] } } };
    settings.SaveSocd(all, 0);
    Check("all keys in one group", settings.ReadSocd()!.Value.Profiles[0].Groups[0].Keys.Count == 81);
    int saves = board.Groups.Saves;
    foreach (var (what, unfit) in new[] { ("one key", new SocdProfile { Groups = { new() { Keys = { 3 } } } }),
        ("a key in two groups", new SocdProfile { Groups = { new() { Keys = { 3, 4 } }, new() { Keys = { 5, 4 } } } }) })
    {
        bool refused = false;
        try { settings.SaveSocd(unfit, 0); } catch (InvalidOperationException) { refused = true; }
        Check($"{what} is not sent", refused && unfit.Problem is not null && board.Groups.Saves == saves);
    }
    board.Busy = 2;
    settings.SaveSocd(pair, 0);
    Check("waits for a busy keyboard", board.Groups.Saves == saves + 1 && settings.ReadSocd()!.Value.Profiles[0].ToBytes().SequenceEqual(pair.ToBytes()));
    board.Groups.Saved[0][8] = 9;
    bool told = false;
    try { settings.ReadSocd(); } catch (KeyboardException) { told = true; }
    Check("groups it does not understand are reported", told);
    board.Busy = 99;
    told = false;
    try { settings.SaveSocd(pair, 0); } catch (KeyboardException) { told = true; }
    Check("a silent keyboard is reported when saving", told);
}
var colours = new SocdProfile();
for (int i = 0; i < 10; i++)
    colours.AddGroup();
Check("the first 10 groups get different colours", colours.Groups.Select(g => g.Colour).Distinct().Count() == 10);

// ---- Switches ----
board = new FakeSettings();
using (var settings = new KeyboardSettings(board))
{
    var sw = board.Switches;
    int a = KeyNamed("A"), last = Array.FindIndex(Keys.All, k => k.Slot == 89), esc = 0;
    KeySwitch[] Now() => settings.ReadSwitches().Keys;
    var fresh = Now();
    Check("a new keyboard has the standard values", fresh.Length == 81 && fresh.All(k => k == new KeySwitch()) && sw.Saves + sw.TypeSaves == 0);
    Check("2.00 mm and 0.30 mm", KeySwitch.Millimetres(fresh[0].Press) == 2 && KeySwitch.Millimetres(fresh[0].RapidPress) == 0.3 && KeySwitch.Steps(0.005) == 1);
    settings.SaveSwitches(fresh, 0);
    Check("nothing new, nothing saved", sw.Saves + sw.TypeSaves == 0);
    var wanted = fresh.ToArray();
    wanted[a] = fresh[a] with { Press = 100, Release = 60, RapidTrigger = true, RapidPress = 20, RapidRelease = 41, Top = 30, Bottom = 0 };
    wanted[last] = fresh[last] with { Press = 660, Release = 259 };
    settings.SaveSwitches(wanted, 0);
    int slot = Keys.All[a].Slot;
    Check("every value arrives where the firmware looks for it", sw.Word(0, 0, slot) == 100 && sw.Word(0, 1, slot) == 60 && sw.Word(0, 2, slot) == 20 && sw.Word(0, 3, slot) == 41
        && sw.Word(0, 6, slot) == 0 && sw.Mode(0, slot) == 0x80 && sw.TopZone(0, slot) == 30 && sw.Word(0, 0, 89) == 660 && sw.Word(0, 1, 89) == 259);
    Check("in one save, and read back the same", sw.Saves == 1 && sw.TypeSaves == 0 && Now().SequenceEqual(wanted));
    Check("other keys and profiles stay as they are", Enumerable.Range(0, 126).Where(i => i != slot && i != 89).All(i => sw.Word(0, 0, i) == 400 && sw.Mode(0, i) == 0) && sw.Word(1, 0, slot) == 400);

    sw.Switch(2);
    Check("another profile has its own settings", settings.ReadSwitches() is { Profile: 2 } two && two.Keys.SequenceEqual(fresh));
    bool told = false;
    try { settings.SaveSwitches(wanted, 0); } catch (KeyboardException) { told = true; }
    Check("settings never end up in another profile", told && sw.Saves == 1 && sw.Word(2, 0, slot) == 400);
    // The case that goes wrong in the firmware if only the changed key is sent
    var types = fresh.Select((k, i) => k with { Type = (byte)KeySwitch.Types[i % 7].Number, Top = 10 }).ToArray();
    settings.SaveSwitches(types, 2);
    sw.Switch(0);
    var mixed = Now();
    Check("switch types belong to all profiles", mixed.Select(k => k.Type).SequenceEqual(types.Select(k => k.Type)) && mixed[a].Press == 100);
    mixed[esc] = mixed[esc] with { Type = 5 };
    settings.SaveSwitches(mixed, 0);
    Check("changing one key's switch leaves the others and the dead zones alone", Now().SequenceEqual(mixed) && sw.TypeSaves == 2);

    sw.Profiles[0][slot] = 0x87;
    sw.Switch(0);
    var paired = Now();
    Check("another function of a key is noticed", paired[a].Special && paired[a].RapidTrigger && !paired[last].Special);
    paired[a] = paired[a] with { RapidTrigger = false };
    settings.SaveSwitches(paired, 0);
    Check("and kept", sw.Mode(0, slot) == 7);
    int saves = sw.Saves;
    foreach (var bad in new[] { paired[a] with { Press = 19 }, paired[a] with { Press = 661 }, paired[a] with { RapidPress = 0 }, paired[a] with { Top = 201 }, paired[a] with { Bottom = -1 } })
    {
        bool refused = false;
        var all81 = paired.ToArray();
        all81[a] = bad;
        try { settings.SaveSwitches(all81, 0); } catch (ArgumentOutOfRangeException) { refused = true; }
        Check($"impossible values are refused ({bad.Press}, {bad.RapidPress}, {bad.Top}, {bad.Bottom})", refused && sw.Saves == saves);
    }
    board.Busy = 2;
    Check("waits for a busy keyboard", Now().SequenceEqual(paired));
    board.Busy = 1;
    paired[a] = paired[a] with { Press = 200 };
    settings.SaveSwitches(paired, 0);
    Check("also when saving", sw.Word(0, 0, slot) == 200);
    sw.Forgetful = true;
    told = false;
    paired[a] = paired[a] with { Type = 4 };
    try { settings.SaveSwitches(paired, 0); } catch (KeyboardException) { told = true; }
    Check("switch types that were not saved are reported", told);
    board.Busy = 999;
    told = false;
    try { Now(); } catch (KeyboardException) { told = true; }
    Check("a silent keyboard is reported for switches", told);
}

// ---- Profiles, sleep times, key maps ----
KeyboardSettings.FactoryTime = TimeSpan.FromMilliseconds(50);
Calibration.StillTime = TimeSpan.FromMilliseconds(400);
string image = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../RT75PRO_official_251211.bin"));
if (File.Exists(image))
{
    byte[] firmware = File.ReadAllBytes(image);
    Check("the usual key functions are those of the official firmware", PretendRest.StandardMap(false).AsSpan().SequenceEqual(firmware.AsSpan(0x218B8, 512)) && PretendRest.StandardMap(true).AsSpan().SequenceEqual(firmware.AsSpan(0x21AB8, 512)));

    // The custom firmware, made from YUNZII's file
    static bool Refused(Action action, string says)
    {
        try { action(); }
        catch (KeyboardException e) { return e.Message.Contains(says); }
        return false;
    }
    byte[] custom = CustomFirmware.Build(firmware);
    Check("the app makes the tested custom firmware", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(custom)) == CustomFirmware.Sum && CustomFirmware.Version == Firmware.Version);
    string built = Path.Combine(Path.GetDirectoryName(image)!, "firmware", $"RT75PRO_custom_v{Firmware.Version}.bin");
    Check("the same bytes as firmware/build.py", !File.Exists(built) || File.ReadAllBytes(built).AsSpan().SequenceEqual(custom));
    byte[] damaged = [.. firmware];
    damaged[0x16000] ^= 1;
    Check("nothing from a changed official file", Refused(() => CustomFirmware.Build(damaged), "not YUNZII's official"));
    string dir = Directory.CreateTempSubdirectory("rt75-import-").FullName;
    byte[] X1(byte[] data)
    {
        var packed = new MemoryStream();
        using (var deflate = new System.IO.Compression.DeflateStream(packed, System.IO.Compression.CompressionLevel.Optimal, true))
            deflate.Write(data);
        byte[] stream = packed.ToArray(), x1 = new byte[stream.Length + 404];
        Random.Shared.NextBytes(x1);
        (x1[0], x1[^1]) = (stream[0], stream[^1]);
        stream.AsSpan(1, stream.Length - 2).CopyTo(x1.AsSpan(203));
        return x1;
    }
    string Write(string name, byte[] data) { string p = Path.Combine(dir, name); File.WriteAllBytes(p, data); return p; }
    string Zip(string name, string entry, byte[] data)
    {
        string p = Path.Combine(dir, name);
        using var zip = System.IO.Compression.ZipFile.Open(p, System.IO.Compression.ZipArchiveMode.Create);
        using var stream = zip.CreateEntry(entry).Open();
        stream.Write(data);
        return p;
    }
    bool Imports(string file)
    {
        string into = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + "-into");
        return Firmware.Import(file, into).IsOfficial && File.ReadAllBytes(Path.Combine(into, Firmware.OfficialFile)).AsSpan().SequenceEqual(firmware);
    }
    Check("takes YUNZII's updater as downloaded", Imports(Zip("updater.zip", "RT75PRO UPGRADE 251211/resources/x1", X1(firmware))));
    Check("takes the file x1", Imports(Write("x1", X1(firmware))));
    Check("takes the firmware itself", Imports(Write("official.bin", firmware)));
    Check("refuses a zip without x1", Refused(() => Firmware.Import(Zip("other.zip", "resources/x2", X1(firmware)), Path.Combine(dir, "no1")), "has no file"));
    Check("refuses other files", Refused(() => Firmware.Import(Write("junk", new byte[3000]), Path.Combine(dir, "no2")), "not YUNZII's firmware file"));
    Check("refuses another firmware packed the same way", Refused(() => Firmware.Import(Write("x1b", X1(custom)), Path.Combine(dir, "no3")), "not the firmware this app was made for"));
    Check("keeps nothing it refused", !Directory.Exists(Path.Combine(dir, "no1")) && !Directory.Exists(Path.Combine(dir, "no2")) && !Directory.Exists(Path.Combine(dir, "no3")));
    Directory.Delete(dir, true);
}
else
    Console.WriteLine("skip the usual key functions: no firmware image here");
Check("every function has its own name and bytes", KeyActions.All.Select(x => x.Action).Distinct().Count() == KeyActions.All.Count && KeyActions.All.Select(x => x.Name).Distinct().Count() == KeyActions.All.Count, KeyActions.All.Count);
Check("every scan code belongs to one key", KeyActions.All.Where(x => x.ScanCode != 0).GroupBy(x => x.ScanCode).All(g => g.Count() == 1) && Keys.All.Where(k => k.ScanCode != 0).All(k => KeyActions.All.Any(x => x.ScanCode == k.ScanCode)));
Check("names of shortcuts", KeyAction.Shortcut([0xE0, 0xE1], 0x29).Name == "Ctrl + Shift + Esc" && KeyAction.Shortcut([0xE0], 6) is { Name: "Ctrl + C", Short: "Ctrl+C" } && new KeyAction(9, 0, 1, 0).Name.StartsWith("Other") && KeyAction.Press(0xE5).Parts is { Key: 0xE5, Modifiers.Length: 0 });

board = new FakeSettings();
using (var settings = new KeyboardSettings(board))
{
    var (sw, rest) = (board.Switches, board.Rest);
    settings.UseProfile(0);
    Check("the profile in use is not saved again", rest.ProfileSaves == 0);
    settings.UseProfile(3);
    Check("changes the profile", sw.Active == 3 && settings.ActiveProfile == 3 && rest.ProfileSaves == 1);
    bool no = false;
    try { settings.UseProfile(4); } catch (ArgumentOutOfRangeException) { no = true; }
    Check("there is no fifth profile", no && rest.ProfileSaves == 1);

    Check("reads the sleep times", settings.ReadSleep() == SleepTimes.Standard);
    settings.SaveSleep(SleepTimes.Standard);
    Check("the same times are not saved again", rest.SleepSaves == 0);
    settings.SaveSleep(new(300, 0, 64800));
    Check("saves sleep times", rest.SleepSaves == 1 && settings.ReadSleep() == new SleepTimes(300, 0, 64800));
    Check("no deep sleep at once, nothing too short or too long", !new SleepTimes(60, 60, 0).Valid && !new SleepTimes(29, 60, 60).Valid && !new SleepTimes(60, 65000, 60).Valid);

    var (map, profile) = settings.ReadKeyMap();
    Check("reads the key map", profile == 3 && map.HasFn && Enumerable.Range(0, KeyMap.Places).All(i => map[i, false] == KeyMap.Standard(i, false) && map[i, true] == KeyMap.Standard(i, true)));
    settings.SaveKeyMap(map, 3);
    Check("the same map is not saved again", rest.MapSaves + rest.FnSaves == 0);
    int caps = KeyNamed("Caps"), a = KeyNamed("A"), right = Array.FindIndex(Keys.All, k => k.Slot == 89);
    map[caps, false] = KeyAction.Shortcut([0xE0], 6);
    map[right, false] = KeyAction.Nothing;
    map[KeyMap.Places - 1, false] = new(1, 0, 0xF4, 0);
    rest.Lose = 1;
    settings.SaveKeyMap(map, 3);
    byte[] expected = PretendRest.StandardMap(false);
    new byte[] { 0, 0, 0xE0, 6 }.CopyTo(expected, 3 * 4);
    new byte[] { 0, 0, 0, 0 }.CopyTo(expected, 89 * 4);
    new byte[] { 1, 0, 0xF4, 0 }.CopyTo(expected, 93 * 4);
    Check("saves the map for this profile only, also if a page got lost", rest.Maps[3].SequenceEqual(expected) && rest.Maps[0].SequenceEqual(PretendRest.StandardMap(false)) && rest.FnSaves == 0 && rest.MapSaves == 2, rest.MapSaves);
    map[a, true] = new(3, 0, 0xE2, 0);
    (rest.System, rest.Set) = (1, 1);
    rest.FnMaps[3][20] = 99;
    (map, _) = settings.ReadKeyMap();
    map[a, true] = new(3, 0, 0xE2, 0);
    settings.SaveKeyMap(map, 3);
    Check("the Fn functions go where the keyboard looks now", rest.FnMaps[3][9 * 4 + 2] == 0xE2 && rest.FnMaps[3][20] == 99 && rest.FnMaps[0].SequenceEqual(PretendRest.StandardMap(true)) && rest.FnSaves == 1 && rest.MapSaves == 2);
    sw.Switch(1);
    no = false;
    try { settings.SaveKeyMap(map, 3); } catch (KeyboardException) { no = true; }
    Check("a key map never ends up in another profile", no && rest.Maps[1].SequenceEqual(PretendRest.StandardMap(false)));

    // Ripples
    map[a, false] = KeyAction.Press(5);         // A types b, and so does B
    map[KeyNamed("Q"), false] = KeyAction.Press(4);
    Keys.Follow(map);
    Check("finds keys by what they type now", Keys.FromScanCode(0x30) == KeyNamed("B") && Keys.FromScanCode(0x1E) == KeyNamed("Q") && Keys.FromScanCode(0x10) == -1 && Keys.FromScanCode(0x2E) == KeyNamed("C") && Keys.FromScanCode(0x3A) == -1);
    Keys.Follow(new(PretendRest.StandardMap(false), PretendRest.StandardMap(true)));
    Check("the standard map finds every key", Keys.All.Select((k, i) => k.ScanCode == 0 || Keys.FromScanCode(k.ScanCode) == i).All(ok => ok));

    // Copying
    board.Groups = new();
    var socd = new SocdProfile();
    socd.AddGroup();
    socd.Groups[0].Keys.AddRange([a, KeyNamed("D")]);
    settings.SaveSocd(socd, 3);
    sw.Profiles[3][9] = 0x83;
    sw.Switch(3);
    var mine = settings.ReadSwitches().Keys.Select(k => k with { Press = 100 }).ToArray();
    settings.SaveSwitches(mine, 3);
    sw.Profiles[0][9] = 0x05;
    sw.Switch(1);
    settings.CopyProfile(3, [0, 2], switches: true, socd: true, keys: true);
    Check("copies a profile to two others", sw.Word(0, 0, 9) == 100 && sw.Word(2, 0, 89) == 100 && rest.Maps[0].SequenceEqual(expected) && rest.Maps[2].SequenceEqual(expected) && board.Groups.Saved[0].SequenceEqual(board.Groups.Saved[3]) && board.Groups.Saved[2][0] != 0);
    Check("not to the one in use, which is in use again", sw.Active == 1 && sw.Word(1, 0, 9) == 400 && rest.Maps[1].SequenceEqual(PretendRest.StandardMap(false)) && board.Groups.Saved[1][0] == 0);
    Check("YUNZII's other functions of a key are not copied", sw.Mode(0, 9) == 0x85 && sw.Mode(2, 9) == 0x80);
    int before = rest.MapSaves;
    settings.CopyProfile(3, [1], switches: false, socd: true, keys: false);
    Check("copies only what is asked for", board.Groups.Saved[1].SequenceEqual(board.Groups.Saved[3]) && rest.MapSaves == before && sw.Word(1, 0, 9) == 400);

    settings.FactoryReset();
    Check("factory reset", rest.Resets == 1 && sw.Active == 0 && settings.ReadSwitches().Keys.All(k => k == new KeySwitch()));

    // Depth
    rest.Press(Keys.All[a].Slot, 270);
    var depths = settings.ReadDepths();
    Check("reads the depth of every key", depths.Length == Keys.All.Length && depths[a] == 270 && depths.Count(d => d != 0) == 1 && settings.ReadReadings()[a] == 2560 - 270);
    rest.Press(Keys.All[a].Slot, 0);
}

// ---- Calibration ----
{
    FakeSettings kept = new();
    var rest = kept.Rest;
    var c = new Calibration();
    rest.Press(Keys.All[5].Slot, 400);          // somebody rests a finger on a key, then lets go
    var run = KeyboardSettings.Use(() => kept, k => { c.Run(k, default); return 0; });
    Thread.Sleep(300);
    rest.Press(Keys.All[5].Slot, 0);
    bool Until(Func<bool> so)
    {
        for (int i = 0; i < 500 && !so(); i++)
            Thread.Sleep(10);
        return so();
    }
    Check("a key that moved starts it again", Until(() => c.Moved == 5) && rest.TopSaves == 0);
    Check("the top is saved once all keys are still", Until(() => c.Now == Calibration.Step.Press && rest.MeasuresBottom) && rest.TopStarts == 2 && rest.TopSaves == 1 && rest.Top.All(t => t == 2560) && c.Moved == -1);
    rest.Press(Keys.All[0].Slot, 505);
    Thread.Sleep(150);
    Check("505 is not enough to be sure", !c.Pressed[0] && c.Down[0] > 0.9);
    for (int i = 0; i < Keys.All.Length; i++)
    {
        rest.Press(Keys.All[i].Slot, 900);
        Thread.Sleep(60);
        if (i == 3)
        {
            Thread.Sleep(200);
            Check("a key counts only once it is released", !c.Pressed[i] && c.Down[i] == 1);
        }
        if (i == Keys.All.Length - 1)
            break;
        rest.Press(Keys.All[i].Slot, 0);
        Check($"key {i}", Until(() => c.Pressed[i]));
    }
    Thread.Sleep(1300);
    Check("waits until the last key is released", c.Now == Calibration.Step.Press && rest.BottomSaves == 0);
    rest.Press(Keys.All[^1].Slot, 0);
    Check("then finishes by itself", run.Wait(5000) && c.Now == Calibration.Step.Finished && rest.BottomSaves == 1 && Keys.All.All(k => rest.Bottom[k.Slot] == 2560 - 900) && !c.Short.Contains(true));

    // Keys that were not pressed all the way down
    kept = new();
    rest = kept.Rest;
    c = new();
    run = KeyboardSettings.Use(() => kept, k => { c.Run(k, default); return 0; });
    Until(() => c.Now == Calibration.Step.Press);
    void PressSome(IEnumerable<int> keys, int amount)
    {
        foreach (int k in keys)
            rest.Press(Keys.All[k].Slot, amount);
        Thread.Sleep(250);
        foreach (int k in keys)
            rest.Press(Keys.All[k].Slot, 0);
        Thread.Sleep(250);
    }
    PressSome([2, 3], 600);
    Check("too few keys to compare", c.Pressed[2] && c.Pressed[3] && !c.Short.Contains(true));
    PressSome(Enumerable.Range(4, Keys.All.Length - 4).Concat([0, 1]), 900);
    Check("points out the keys that moved less", Enumerable.Range(0, Keys.All.Length).Where(i => c.Short[i]).SequenceEqual([2, 3]));
    Thread.Sleep(1300);
    Check("and waits for them", !run.IsCompleted && rest.BottomSaves == 0);
    PressSome([2], 900);
    Check("pressed all the way down, one is fine", !c.Short[2] && c.Short[3] && !run.IsCompleted);
    PressSome([3], 610);
    Check("and one that simply moves less is accepted", run.Wait(5000) && rest.BottomSaves == 1 && rest.Bottom[Keys.All[2].Slot] == 2560 - 900 && rest.Bottom[Keys.All[3].Slot] == 2560 - 610);

    kept = new();
    var early = new CancellationTokenSource();
    c = new();
    run = KeyboardSettings.Use(() => kept, k => { c.Run(k, early.Token); return 0; });
    Until(() => c.Now == Calibration.Step.Press);
    kept.Rest.Press(9, 800);
    Thread.Sleep(250);
    early.Cancel();
    Check("can be finished early", run.Wait(5000) && kept.Rest is { BottomSaves: 1, MeasuresBottom: false } && kept.Rest.Bottom.Count(b => b != 0) == 1);

    // Live depth makes way for everything else
    int frames = 0;
    var off = new CancellationTokenSource();
    var follow = KeyboardSettings.Follow(() => kept, k => { k.ReadDepths(); frames++; }, off.Token);
    Until(() => frames > 3);
    var other = KeyboardSettings.Use(() => kept, k => k.ActiveProfile);
    Check("live depth lets others in", other.Wait(3000));
    int then = frames;
    Check("and goes on afterwards", Until(() => frames > then + 3));
    off.Cancel();
    Check("until it is stopped", follow.Wait(3000));
}

// ---- By radio, through the receiver ----
{
    bool Fails(Action action, string says)
    {
        try { action(); }
        catch (KeyboardException e) { return e.Message.Contains(says); }
        return false;
    }
    var kept = new FakeSettings { Groups = new() };
    var air = new PretendReceiver(kept);
    int a = KeyNamed("A"), slot = Keys.All[a].Slot;
    using (var settings = new KeyboardSettings(new ReceiverPipe(air)))
    {
        var (sw, rest) = (kept.Switches, kept.Rest);
        Check("Receiver: reads the same as by cable", settings is { Wireless: true, ActiveProfile: 0, PollingRate: 8000 } && settings.ReadSleep() == SleepTimes.Standard && settings.ReadSwitches().Keys.All(k => k == new KeySwitch())
            && settings.ReadKeyMap().Map.Table(false).SequenceEqual(PretendRest.StandardMap(false)));
        rest.Press(slot, 270);
        Check("Receiver: live depth", settings.ReadDepths()[a] == 270);
        rest.Press(slot, 0);
        bool tooFast = false;
        try { settings.SetPollingRate(8000); } catch (ArgumentOutOfRangeException) { tooFast = true; }
        Check("Receiver: 4000 Hz is the fastest polling rate", tooFast && kept.Writes == 0 && KeyboardSettings.RatesBy(true).SequenceEqual([4000, 2000, 1000, 500, 250, 125]));
        settings.SetPollingRate(1000);
        var fresh = settings.ReadSwitches().Keys;
        var wanted = fresh.ToArray();
        wanted[a] = fresh[a] with { Press = 100, RapidTrigger = true };
        settings.SaveSwitches(wanted, 0);
        Check("Receiver: saves", kept.Rate == 3 && sw.Word(0, 0, slot) == 100 && sw.Saves == 1 && sw.TypeSaves == 0 && settings.ReadSwitches().Keys.SequenceEqual(wanted));

        // Answers that come late. Pages of switch settings have no header, so one could pass for another.
        for (int i = 0; i < 126; i++)
            (sw.Profiles[0][0x80 + i], sw.Profiles[0][0x180 + i]) = ((byte)(50 + i), (byte)(60 + i));
        sw.Switch(0);
        var good = settings.ReadSwitches().Keys;
        bool same = true;
        foreach (int late in new[] { 480, 503, 560, 700, 990 })
        {
            (air.Late, air.LateAnswers) = (TimeSpan.FromMilliseconds(late), 2);
            same &= settings.ReadSwitches().Keys.SequenceEqual(good);
        }
        Check("Receiver: late answers are never taken for others", same && good[a].Press != good[a + 1].Press);
        (air.Late, air.LateAnswers) = (TimeSpan.FromMilliseconds(700), 1);
        settings.ReadDepths();
        air.LateAnswers = 1;
        _ = new KeyboardSettings(new ReceiverPipe(air));
        Check("Receiver: nor by whoever opens it next", settings.ReadSwitches().Keys.SequenceEqual(good));

        // Packets that get lost
        air.LoseQuestions = 3;
        Check("Receiver: asks again when a question got lost", settings.ReadSwitches().Keys.SequenceEqual(good));
        air.LoseSets = 1;
        settings.UseProfile(2);
        air.LoseSets = 1;
        settings.SetPollingRate(500);
        air.LoseSets = 1;
        settings.SaveSleep(new(300, 600, 1800));
        Check("Receiver: and sends again when a setting got lost", sw.Active == 2 && kept.Rate == 4 && settings.ReadSleep() == new SleepTimes(300, 600, 1800));
        air.LoseSets = 2;
        wanted = settings.ReadSwitches().Keys;
        wanted[a] = wanted[a] with { Press = 90, Top = 20 };
        settings.SaveSwitches(wanted, 2);
        Check("Receiver: also for pages of switch settings", sw.Word(2, 0, slot) == 90 && sw.TopZone(2, slot) == 20);
        wanted[a] = wanted[a] with { Press = 110 };
        (air.Losing, air.LoseSets) = (r => r[0] == 0x65 && r[4] == 1, 1);
        settings.SaveSwitches(wanted, 2);
        Check("Receiver: and when only the command to save got lost", sw.Word(2, 0, slot) == 110 && sw.TopZone(2, slot) == 20 && air.LoseSets == 0);
        (air.Losing, air.LoseSets) = (r => r[0] == 0x65 && r[4] == 1, 99);
        wanted[a] = wanted[a] with { Press = 120 };
        Check("Receiver: if it never arrives, that is reported", Fails(() => settings.SaveSwitches(wanted, 2), "did not take") && sw.Word(2, 0, slot) == 110);
        (air.Losing, air.LoseSets) = (_ => true, 1);
        sw.Switch(2);
        var map = settings.ReadKeyMap().Map;
        map[a, false] = KeyAction.Press(5);
        settings.SaveKeyMap(map, 2);
        Check("Receiver: key functions", rest.Maps[2].SequenceEqual(map.Table(false).ToArray()));

        // What only works by cable
        int radio = air.Radio, saves = sw.Saves;
        wanted = settings.ReadSwitches().Keys;
        radio = air.Radio;
        Check("Receiver: no SOCD groups, reset or calibration by radio", Fails(() => settings.ReadSocd(), "by cable") && Fails(() => settings.SaveSocd(pair, 0), "by cable") && Fails(settings.FactoryReset, "by cable")
            && Fails(settings.StartMeasuringTop, "by cable") && Fails(() => settings.CopyProfile(0, [1], true, true, true), "by cable") && air.Radio - radio <= 4 * 5);       // it may only ask for the firmware
        wanted[a] = wanted[a] with { Type = 4, Press = 130 };
        Check("Receiver: nor switch types, and then nothing is saved", Fails(() => settings.SaveSwitches(wanted, 2), "by cable") && sw.TypeSaves == 0 && sw.Saves == saves);
        int writes = rest.ProfileSaves;
        settings.CopyProfile(2, [3], switches: true, socd: false, keys: true);
        Check("Receiver: copies a profile without them", sw.Word(3, 0, slot) == 110 && rest.Maps[3].SequenceEqual(rest.Maps[2]) && sw.Active == 2 && rest.ProfileSaves == writes + 2);
    }

    // Commands for the receiver itself must not get through, whatever the rest of the app does.
    var pipe = new ReceiverPipe(air);
    bool refused = true;
    foreach (byte bad in new byte[] { 0xF0, 0xF6, 0xF7, 0xF8, 0xFC, 0xFE, 0xFF, 0x7A, 0x7F, 0xC5 })
    {
        var report = new byte[64];
        (report[0], report[7]) = (bad, (byte)(0xFF - bad));
        try { pipe.Set(report); refused = false; } catch (InvalidOperationException) { }
    }
    Check("Receiver: dangerous commands are refused", refused);

    foreach (var other in new[] { new FakeSettings { Device = 2445 }, new FakeSettings { Version = 0x0512 } })
        Check($"Receiver: another keyboard behind it is refused ({other.Device}, {other.Version:X4})", Fails(() => _ = new KeyboardSettings(new ReceiverPipe(new PretendReceiver(other))), "does not know"));

    // Which connection, and the battery
    kept = new();
    air = new(kept);
    IFeaturePipe? cable = null, stick = null;
    var link = new LinkWatch(() => cable, () => stick);
    double now = 0;
    LinkInfo Look() => link.Look(TimeSpan.FromSeconds(now += 3));
    Check("Link: nothing there", Look() == new LinkInfo(Link.None) && link.Open() is null);
    stick = air;
    Check("Link: the receiver, with the battery", Look() == new LinkInfo(Link.Receiver, 80, true) && air.Radio == 1);
    int before = air.Radio;
    air.Battery = 55;
    for (int i = 0; i < 50; i++)
        Look();
    Check("Link: following the battery sends nothing by radio, or the keyboard would never sleep", link.Now.Battery == 55 && air.Radio == before);
    air.Flag = true;
    Check("Link: the receiver's sign does not mean charging", Look() == new LinkInfo(Link.Receiver, 55, true));
    air.Flag = false;
    Check("Link: nor does it later", Look() == new LinkInfo(Link.Receiver, 55, true));
    (air.Flag, air.Asleep) = (true, true);
    Check("Link: but it can mean that the keyboard went away", Look() == new LinkInfo(Link.Receiver, 55));
    Check("Link: asking a sleeping keyboard says what to do", Fails(() => KeyboardSettings.Use(link.Open, k => k.ActiveProfile).GetAwaiter().GetResult(), "press a key"));
    before = air.Radio;
    Look();
    Check("Link: does not ask all the time", air.Radio == before);
    (air.Flag, air.Asleep) = (false, false);
    Check("Link: awake again", Look().Awake);
    air.Asleep = true;
    air.Flag = true;
    Look();
    air.Asleep = false;
    before = air.Radio;
    bool quiet = !link.WokeUp;
    link.Heard();
    Check("Link: a key press is a reason to ask at once", quiet && link.WokeUp && Look().Awake && !link.WokeUp && air.Radio == before + 1);
    air.Battery = 0;
    Check("Link: 0% means that it is not known yet", Look().Battery is null);
    cable = kept;
    Check("Link: the cable comes first", Look() == new LinkInfo(Link.Cable, Awake: true) && link.Open() == kept);
    cable = null;
    air.Unplugged = true;
    Check("Link: a receiver that goes away in between", Look().Link == Link.None);
    stick = null;
    Check("Link: nothing again", Look().Link == Link.None);

    // ---- The custom firmware version 5, by radio ----
    var ours = new PretendOurs { Power = true, NotFull = true };
    kept = new() { Groups = new(), Ours = ours };
    stick = air = new(kept) { HearsGroups = true };
    Check("Version 5: knows the battery better than the receiver, and that it charges", Look() == new LinkInfo(Link.Receiver, 64, true, Power: true, Charging: true, Ours: true), link.Now);
    (ours.NotFull, ours.Battery) = (false, 100);
    Check("Version 5: full", Look() == new LinkInfo(Link.Receiver, 100, true, Power: true, Ours: true));
    (ours.Power, ours.Battery) = (false, 0);
    Check("Version 5: while it does not know the battery, the receiver may", Look() == new LinkInfo(Link.Receiver, 80, true, Ours: true));
    air.LoseQuestions = 1;
    Check("Version 5: a lost question is not sleep", Look().Awake);
    (air.Asleep, ours.Battery) = (true, 90);
    Check("Version 5: asleep", Look() is { Awake: false, Ours: true });
    air.Asleep = false;
    link.Heard();
    Check("Version 5: awake again", Look() is { Awake: true, Battery: 90 });
    cable = kept;
    ours.Wired = ours.Power = true;
    Check("Version 5: battery by cable", Look() == new LinkInfo(Link.Cable, 90, true, Power: true, Ours: true), link.Now);
    cable = null;
    ours.Wired = ours.Power = false;
    ours.Battery = 64;

    using (var settings = new KeyboardSettings(new ReceiverPipe(air)))
    {
        Check("Version 5: SOCD groups by radio", settings.ReachesSocd && settings.ReadSocd()!.Value.Profiles.All(p => p.Groups.Count == 0));
        settings.SaveSocd(pair, 1);
        var lots = new SocdProfile { Groups = [.. Enumerable.Range(0, 40).Select(i => new SocdGroup { Keys = [2 * i, 2 * i + 1] })] };
        Check("Version 5: saved for one profile", kept.Groups.Saves == 1 && kept.Groups.Saved[1].SequenceEqual(pair.ToBytes()) && kept.Groups.Saved[0][0] == 0);
        (air.Losing, air.LoseSets) = (r => r[0] == 0x6A, 1);
        settings.SaveSocd(lots, null);
        Check("Version 5: for all, although a part got lost", air.LoseSets == 0 && kept.Groups.Saves == 2 && kept.Groups.Saved.All(s => s.SequenceEqual(lots.ToBytes())));
        (air.Losing, air.LoseSets) = (r => r[0] == 0x6A && r[1] == 0xFF, 99);
        Check("Version 5: if it never arrives, that is reported", Fails(() => settings.SaveSocd(pair, null), "did not take"));
        (air.Losing, air.LoseSets) = (_ => true, 0);
        Check("Version 5: the rest still needs the cable", Fails(settings.FactoryReset, "by cable"));
        settings.CopyProfile(0, [2], switches: false, socd: true, keys: false);
        Check("Version 5: copies groups", kept.Groups.Saves == 3);
        Check("Version 5: the polling rate is for the cable", !settings.LimitsRadio);
    }
    ours.RadioRate = true;
    foreach (var way in new IFeaturePipe[] { new ReceiverPipe(air), kept })
    {
        var settings = new KeyboardSettings(way);
        Check("Version 6: the polling rate counts by radio", settings.LimitsRadio && settings.ReachesSocd);
        settings.SetPollingRate(settings.PollingRate == 500 ? 2000 : 500);
        Check("Version 6: and can be changed there", settings.PollingRate is 500 or 2000);
    }

    // Colours
    var rainbow = Keys.All.Select((_, i) => new Rgb((byte)(i * 3), (byte)(255 - i * 3), (byte)(i * 37))).ToArray();
    foreach (var (format, pages, off) in new[] { (RadioFormat.Full, 3, 12), (RadioFormat.Fast, 2, 20) })
    {
        ours = kept.Ours = new();
        using var lights = new RadioColours(new(air));
        lights.Show(rainbow);
        bool ignored = ours.Pages == 0;
        lights.Start(format);
        lights.Show(rainbow);
        int difference = ours.Lights.Zip(rainbow).Max(p => Math.Max(Math.Abs(p.First.R - p.Second.R), Math.Max(Math.Abs(p.First.G - p.Second.G), Math.Abs(p.First.B - p.Second.B))));
        Check($"Radio colours ({format}): a whole picture in {pages} packets", ignored && ours.Pages == pages && difference <= off && ours.Fade * 3 is 45 or 30, $"off by {difference}");
        lights.Show(rainbow);
        bool still = ours.Pages == pages;
        rainbow[80] = rainbow[80] with { R = (byte)(255 - rainbow[80].R) };
        lights.Show(rainbow);
        Check($"Radio colours ({format}): sends only what changed", still && ours.Pages == pages + 1 && lights.Status() is { Live: true });
        var edges = Enumerable.Range(0, 81).Select(i => (i % 3) switch { 0 => new Rgb(255, 255, 255), 1 => new Rgb(0, 0, 0), _ => new Rgb(1, 1, 1) }).ToArray();
        lights.Show(edges);
        Check($"Radio colours ({format}): black and white are exact, the darkest is not black", ours.Lights[0] == edges[0] && ours.Lights[1] == edges[1] && ours.Lights[2].R is > 0 and < 6, ours.Lights[2]);
        lights.Stop();
        Check($"Radio colours ({format}): stop", lights.Status() is { Live: false });
    }

    // The player by radio
    bool Until(Func<bool> done, int milliseconds = 6000)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < milliseconds; Thread.Sleep(5))
            if (done())
                return true;
        return false;
    }
    ours = kept.Ours = new();
    var info = new LinkInfo(Link.None);
    var now3 = new Rgb(255, 0, 0);
    int frame = 0;
    bool moves = true;
    using (var radio = new RadioPlayer(p => { Array.Fill(p, now3); if (moves) p[frame++ % 81] = new(0, 0, 255); }, () => stick, () => info))
    {
        Thread.Sleep(300);
        Check("Radio lighting: waits for the receiver", radio.State == LinkState.Searching && ours.Starts == 0);
        info = new(Link.Receiver, 80, true);
        Thread.Sleep(300);
        Check("Radio lighting: not with version 4", radio.State == LinkState.TooOld && ours.Starts == 0);
        info = info with { Ours = true };
        Thread.Sleep(2500);
        Check("Radio lighting: streams", radio.State == LinkState.Streaming && ours.Live && ours.Starts == 1 && ours.LastPage < 3 && ours.Lights.Count(c => c == now3) >= 78 && radio.PerSecond is > 5 and <= 31, radio.PerSecond);
        radio.Format = RadioFormat.Fast;
        Thread.Sleep(2500);
        Check("Radio lighting: the other format", radio.State == LinkState.Streaming && ours.LastPage >= 0x10 && ours.Fade == 10 && radio.PerSecond is > 5 and <= 41, radio.PerSecond);
        radio.Rate = 15;
        Thread.Sleep(2200);
        Check("Radio lighting: a chosen rate below the most", radio.PerSecond is >= 12 and <= 16, radio.PerSecond);
        radio.Rate = Player.Usual;

        // Others come first, also for long; afterwards the lights return by themselves.
        bool done = KeyboardSettings.Use(link.Open, k => k.ReadSwitches().Keys.Length).Wait(5000);
        Check("Radio lighting: lets others at the keyboard", done);
        int seen = 0;
        for (int i = 0; i < 5; i++)
            KeyboardSettings.IfFree(() => seen++);
        Check("Radio lighting: and the battery level through", seen == 5, seen);
        KeyboardSettings.Alone(() => { Thread.Sleep(3500); return 0; });
        bool gone = !ours.Live;
        Check("Radio lighting: returns after a long break", gone && Until(() => ours.Live && radio.State == LinkState.Streaming));

        Thread.Sleep(1500);
        ours.ChooseEffect();
        Check("Radio lighting: leaves an effect chosen with Fn alone", Until(() => radio.State == LinkState.KeyboardEffect));
        int starts = ours.Starts;
        Thread.Sleep(4500);
        Check("Radio lighting: for good", radio.State == LinkState.KeyboardEffect && ours.Starts == starts);
        radio.TakeControl();
        Check("Radio lighting: until asked", Until(() => ours.Live && radio.State == LinkState.Streaming));

        // Nothing moves, a page gets lost, the start gets lost, the keyboard is busy
        moves = false;
        Thread.Sleep(300);
        (air.Losing, air.LoseSets) = (r => r[0] == 0x6B, 1);
        now3 = new(0, 255, 0);
        Check("Radio lighting: a lost page is sent again", Until(() => air.LoseSets == 0 && ours.Lights.All(c => c == now3), 2500));
        int pagesThen = ours.Pages;
        Thread.Sleep(3000);
        Check("Radio lighting: a still picture costs little", ours.Live && ours.Pages - pagesThen is >= 4 and <= 8, ours.Pages - pagesThen);
        radio.Paused = true;
        Check("Radio lighting: pause gives the lights back", Until(() => radio.State == LinkState.Paused && !ours.Live, 1000));
        ours.Storing = true;
        radio.Paused = false;
        Thread.Sleep(350);
        bool waits = !ours.Live;
        ours.Storing = false;
        Check("Radio lighting: asks again while the keyboard is busy saving", waits && Until(() => ours.Live && radio.State == LinkState.Streaming, 2000));

        info = info with { Awake = false };
        air.Asleep = true;
        Thread.Sleep(300);
        int radioThen = air.Radio;
        Thread.Sleep(1000);
        Check("Radio lighting: sends nothing to a sleeping keyboard", radio.State == LinkState.Asleep && air.Radio == radioThen);
        Thread.Sleep(2500);
        air.Asleep = false;
        info = info with { Awake = true };
        Check("Radio lighting: goes on when it is awake", Until(() => ours.Live && radio.State == LinkState.Streaming, 1500));
        radio.Format = null;
        Check("Radio lighting: can be switched off", Until(() => radio.State == LinkState.Off && !ours.Live, 1000));
        radio.Format = RadioFormat.Full;
        Until(() => ours.Live);
        air.Unplugged = true;
        bool noticed = Until(() => radio.State == LinkState.Searching, 1000);
        air.Unplugged = false;
        Check("Radio lighting: survives unplugging the receiver", noticed && Until(() => ours.Live && radio.State == LinkState.Streaming));
    }
    Check("Radio lighting: the keyboard's own effect returns at the end", !ours.Live);
}

// ---- Profiles in a file on the PC ----
{
    bool Says(Action action, string what)
    {
        try { action(); }
        catch (Exception e) when (e is KeyboardException or InvalidDataException) { return e.Message.Contains(what); }
        return false;
    }
    var old = new FakeSettings { Groups = new(), Rate = 3 };
    var settings = new KeyboardSettings(old);
    int a = KeyNamed("A"), w = KeyNamed("W");
    for (int p = 0; p < 4; p++)
    {
        settings.UseProfile(p);
        var keys = settings.ReadSwitches().Keys;
        keys[a] = keys[a] with { Press = 100 + p, Release = 90 + p, RapidTrigger = p % 2 == 0, RapidPress = 10 + p, RapidRelease = 20 + p, Top = p, Bottom = 40 + p };
        if (p == 0)
            keys[w] = keys[w] with { Type = 5 };
        settings.SaveSwitches(keys, p);
        var map = settings.ReadKeyMap().Map;
        map[a, false] = KeyAction.Press((byte)(4 + p));
        if (p == 0)
            map[w, true] = KeyAction.Press(0x3A);
        settings.SaveKeyMap(map, p);
        settings.SaveSocd(new() { On = p != 1, Groups = { new() { Rule = SocdRule.Deepest, Colour = new(1, 2, 3), Keys = { p, 10 + p } } } }, p);
    }
    settings.SaveSleep(new(300, 0, 3600));
    settings.UseProfile(2);
    string Everything(FakeSettings k) => string.Join("|", k.Switches.Profiles.Concat([k.Switches.LiveTypes]).Concat(k.Rest.Maps).Concat(k.Rest.FnMaps).Concat(k.Groups!.Saved).Append(k.Rest.Sleep).Select(Convert.ToHexString)) + k.Rate + k.Switches.Active;
    string was = Everything(old);
    static string Content(KeyboardBackup b) => b.Write() is var text ? text[text.IndexOf("\"profiles\"")..] : "";
    var steps = new List<int>();
    var all = settings.ReadBackup(null, steps.Add);
    Check("Backup: reading changes nothing, and returns to the profile in use", Everything(old) == was && steps.SequenceEqual([0, 1, 2, 3]));
    string root = Directory.CreateTempSubdirectory("rt75-profiles-").FullName;
    var store = new LayerStore(root);
    Check("Backup: none at first", store.BackupNames.Count == 0);
    store.SaveBackup("Before version 5", all);
    Check("Backup: in a file of its own", store.BackupNames.SequenceEqual(["Before version 5"]) && store.BackupExists("before version 5") && store.PresetNames.Count == 0);
    all = store.LoadBackup("Before version 5");

    var blank = new FakeSettings { Groups = new() };
    var target = new KeyboardSettings(blank);
    target.RestoreAll(all);
    // The last bytes of the list of types and the place for the witness belong to no key.
    Check("Backup: a keyboard as new gets everything back", Content(new KeyboardSettings(blank).ReadBackup(null)) == Content(all) && blank.Switches.Active == 2 && blank.Rate == 3
        && blank.Switches.Word(3, 0, Keys.All[a].Slot) == 103 && blank.Switches.LiveTypes[Keys.All[w].Slot] == 5 && blank.Groups.Saved.Zip(old.Groups.Saved).All(g => g.First.SequenceEqual(g.Second)));
    var (s1, s2, s3, s4, s5) = (blank.Switches.Saves, blank.Switches.TypeSaves, blank.Rest.MapSaves, blank.Groups.Saves, blank.Rest.SleepSaves);
    target.RestoreAll(all);
    Check("Backup: what is there already is not written again", (s1, s2, s3, s4, s5) == (blank.Switches.Saves, blank.Switches.TypeSaves, blank.Rest.MapSaves, blank.Groups.Saves, blank.Rest.SleepSaves));

    // One profile
    blank = new() { Groups = new() };
    target = new(blank);
    blank.Switches.Profiles[0][Keys.All[a].Slot] = 5;                            // YUNZII's function of a key
    blank.Switches.Switch(0);
    target.RestoreProfile(all, 3, 0);
    Check("Backup: one profile into another one", blank.Switches.Word(0, 0, Keys.All[a].Slot) == 103 && blank.Rest.Maps[0].SequenceEqual(old.Rest.Maps[3]) && blank.Groups.Saved[0].SequenceEqual(old.Groups.Saved[3]));
    Check("Backup: leaves the others, Fn, types, sleep and the rate alone", blank.Switches.Word(3, 0, Keys.All[a].Slot) == 400 && blank.Rest.FnSaves == 0 && blank.Switches.TypeSaves == 0 && blank.Rest.SleepSaves == 0 && blank.Rate == 0 && blank.Switches.Active == 0);
    Check("Backup: and YUNZII's function of a key", blank.Switches.Mode(0, Keys.All[a].Slot) == 5);
    var single = settings.ReadBackup(1);
    store.SaveBackup("One", single);
    single = store.LoadBackup("One");
    target.RestoreProfile(single, 1, 2);
    Check("Backup: a file with one profile", single is { Whole: null, Profiles.Count: 1 } && old.Switches.Active == 2 && blank.Switches.Word(2, 0, Keys.All[a].Slot) == 101 && blank.Groups.Saved[2].SequenceEqual(old.Groups.Saved[1]));

    // What must not get into a keyboard
    string file = all.Write();
    Check("Backup: a changed file is refused", Says(() => KeyboardBackup.Read(file.Replace("103", "104")), "changed or damaged") && Says(() => KeyboardBackup.Read(file[..^40]), "damaged") && Says(() => KeyboardBackup.Read("{}"), "another version") && Says(() => KeyboardBackup.Read("[]"), "damaged"));
    blank = new() { Groups = new() };
    target = new(blank);
    was = Everything(blank);
    all.Profiles[2].Switches[a] = all.Profiles[2].Switches[a] with { Press = 9999 };
    Check("Backup: impossible values are refused, before anything is changed", Says(() => target.RestoreAll(all), "limits") && Everything(blank) == was);
    all = KeyboardBackup.Read(file);
    var official = new FakeSettings();
    Check("Backup: nor are groups lost quietly", Says(() => new KeyboardSettings(official).RestoreAll(all), "SOCD") && official.Switches.Saves == 0 && official.Rest.ProfileSaves == 0);
    var plain = new KeyboardSettings(official).ReadBackup(null);
    target.RestoreAll(KeyboardBackup.Read(plain.Write()));
    Check("Backup: official firmware can be saved too", plain.Profiles[0].Socd is null && blank.Groups.Saves == 0);
    var radio = new KeyboardSettings(new ReceiverPipe(new PretendReceiver(new FakeSettings { Groups = new(), Ours = new() }) { HearsGroups = true }));
    Check("Backup: only by cable", Says(() => radio.ReadBackup(null), "by cable") && Says(() => radio.RestoreAll(all), "by cable") && Says(() => radio.RestoreProfile(all, 0, 0), "by cable"));
    store.DeleteBackup("One");
    Check("Backup: can be deleted", store.BackupNames.Count == 1);
    Directory.Delete(root, true);
}

// ---- The folder under the app's old name ----
{
    string root = Directory.CreateTempSubdirectory("rt75-folder-").FullName, was = Path.Combine(root, "old"), becomes = Path.Combine(root, "new");
    Directory.CreateDirectory(was);
    Directory.CreateDirectory(becomes);
    var (old, store) = (new LayerStore(was), new LayerStore(becomes));
    Check("nothing to take over", !store.TakeOver(was) && !store.TakeOver(Path.Combine(root, "missing")) && Directory.GetFileSystemEntries(becomes).Length == 0);
    old.Save([new(new Solid())]);
    old.SavePreset("Mine", [new(new Ripple())]);
    old.SaveSettings(new() { SwitchAutomatically = true });
    Check("takes over layers, presets and settings", store.TakeOver(was) && store.Load()![0].Effect is Solid && store.PresetNames.SequenceEqual(["Mine"]) && store.LoadSettings().SwitchAutomatically);
    Check("and leaves the old ones", old.Load()!.Count == 1 && old.PresetNames.Count == 1 && old.LoadSettings().SwitchAutomatically);
    store.Save([]);
    Check("only once", !store.TakeOver(was) && store.Load()!.Count == 0);
    Directory.Delete(root, true);
}

// ---- Automatic switching ----
{
    var auto = new AutoSwitch();
    SwitchRule[] rules = [new() { Program = "Game.exe", Profile = 1, Preset = "Red" }, new() { Program = "paint.exe", Preset = "Blue" }, new() { Program = "other.exe", Profile = 2 }];
    double now = 0;
    (string?, int?) After(string program, double seconds)
    {
        for (double end = now + seconds; now < end; now += 0.5)
            auto.Tick(rules, program, TimeSpan.FromSeconds(now));
        return (auto.Preset, auto.Profile);
    }
    Check("nothing is decided at once", After("explorer.exe", 1) == (null, null) && !auto.Decided);
    After("explorer.exe", 20);
    Check("other programs change nothing", (auto.Preset, auto.Profile) == (null, null) && auto.Decided);
    Check("lighting first", After("GAME.EXE", 1.5) == ("Red", null));
    Check("then the profile", After("GAME.EXE", 1.5) == ("Red", 1));
    Check("a short look elsewhere keeps the profile", After("explorer.exe", 10) == (null, 1) && After("game.exe", 5) == ("Red", 1));
    Check("a rule without a profile goes back to the usual one, later", After("paint.exe", 10) == ("Blue", 1) && After("paint.exe", 6) == ("Blue", null));
    After("game.exe", 5);
    Check("from one program to the next", After("other.exe", 3) == (null, 2));
    After("game.exe", 5);
    Check("this app shows the user's layers and keeps the profile", After("", 60) == (null, 1));
    auto.Stop();
    Check("off means off", auto is { Preset: null, Profile: null, Decided: false });

    var pretend = new FakeSettings();
    pretend.Switches.Switch(3);
    using var keyboard = new KeyboardSettings(pretend);
    int? back = AutoSwitch.Apply(keyboard, 1, null);
    Check("remembers the profile from before", back == 3 && pretend.Switches.Active == 1);
    back = AutoSwitch.Apply(keyboard, 2, back);
    Check("also from program to program", back == 3 && pretend.Switches.Active == 2);
    Check("and goes back to it", AutoSwitch.Apply(keyboard, null, back) is null && pretend.Switches.Active == 3 && pretend.Rest.ProfileSaves == 3);

    var text = new AppSettings { SwitchAutomatically = true, ReturnTo = 3, Rules = [.. rules] }.Write();
    var read = AppSettings.Read(text);
    Check("settings are read back the same", read.Write() == text && read.Rules[1] is { Program: "paint.exe", Profile: null, Preset: "Blue" } && !new AppSettings().SwitchAutomatically);
    foreach (string bad in new[] { "", "null", "[]", "{\"version\":2}", "{\"version\":1,\"rules\":[null]}", "{\"version\":1,\"rules\":[{\"program\":\"a\",\"profile\":4}]}", "{\"version\":1,\"returnTo\":-1}", "{\"version\":1,\"rules\":null}" })
    {
        bool no = false;
        try { AppSettings.Read(bad); } catch (InvalidDataException) { no = true; }
        Check($"damaged settings refused: {bad}", no);
    }
    string apart = Directory.CreateTempSubdirectory("rt75-settings-").FullName;
    var store = new LayerStore(apart);
    Check("no settings yet", store.LoadSettings() is { SwitchAutomatically: false, Rules.Count: 0 });
    store.SaveSettings(read);
    Check("settings file", store.LoadSettings().Write() == text);
    File.WriteAllText(Path.Combine(apart, "settings.json"), "{");
    bool said = false;
    try { store.LoadSettings(); } catch (InvalidDataException) { said = true; }
    Check("a damaged file is kept aside", said && Directory.GetFiles(apart, "settings-unreadable-*.json").Length == 1);
    Directory.Delete(apart, true);

    var both = new LayerStack();
    both.Layers.Add(new(new Solid()));
    var lit = new Rgb[Keys.All.Length];
    both.Instead = [];
    both.Render(0, lit);
    bool dark = lit.All(p => p == default);
    both.Instead = null;
    both.Render(0, lit);
    Check("layers for a program are shown instead of the user's", dark && lit.All(p => p != default) && both.Layers.Count == 1);
}

Console.WriteLine(failed == 0 ? "\nAll passed." : $"\n{failed} FAILED.");
return failed == 0 ? 0 : 1;

/// <summary>Answers like command() in the first custom firmware, and fails on anything the app should never send.</summary>
sealed class FakeKeyboard : IReportPipe
{
    readonly Queue<byte[]> replies = [];
    public readonly Rgb[] Lights = new Rgb[81];
    public string Name = "RT75LIVE";
    public bool Direct, Noise;
    public byte Features;
    public volatile bool Unplugged;
    public int Pictures, Messages;

    public void Write(ReadOnlySpan<byte> rx)
    {
        if (Unplugged)
            throw new IOException("Unplugged.");
        Messages++;
        var tx = rx.ToArray();
        if (Noise)
            replies.Enqueue([0x08, 0x41, .. new byte[30]]);
        switch (rx[0], rx[1])
        {
            case (0xFE, 0x00):
                Array.Clear(tx);
                tx[0] = 6;
                Encoding.ASCII.GetBytes(Name).CopyTo(tx, 4);
                tx[12] = 1;
                tx[13] = Features;
                break;
            case (0x08, 0x41): Array.Clear(tx, 2, 30); tx[2] = (byte)(Direct ? 1 : 0); tx[7] = 255; break;
            case (0x08, 0x43): Array.Clear(tx, 2, 30); tx[2] = 81; break;
            case (0x08, 0x44):
                Array.Clear(tx, 2, 30);
                tx[5] = (byte)Keys.All[rx[2]].Row;
                tx[6] = (byte)Keys.All[rx[2]].Col;
                break;
            case (0x07, 0x41) when rx[2] == 1 && rx[3] == 0: Direct = true; break;
            case (0x07, 0x42) when rx[4] <= 9 && rx[2] + rx[4] <= 81:
                Pictures++;
                for (int i = 0; i < rx[4]; i++)
                    Lights[rx[2] + i] = KeyboardColour.ToRgb(rx[5 + i * 3], rx[6 + i * 3], rx[7 + i * 3]);
                break;
            default: throw new Exception($"The app sent {Convert.ToHexString(rx)}");
        }
        replies.Enqueue(tx);
    }

    public byte[]? Read(int milliseconds) => replies.TryDequeue(out var r) ? r : null;
    public void Dispose() { }
}

/// <summary>Answers like FUN_08013490 in the official firmware: one buffer, in which unanswered requests come back unchanged.</summary>
sealed class FakeSettings : IFeaturePipe
{
    byte[] buffer = new byte[64];
    public int Device = 2865, Version = 0x0511, Writes;
    public byte Rate;
    /// <summary>How many requests it will not get round to.</summary>
    public int Busy;
    public bool Stubborn;
    /// <summary>Null with firmware that does not know SOCD groups, which leaves the question unchanged.</summary>
    public PretendGroups? Groups;
    /// <summary>Null before the custom firmware version 5.</summary>
    public PretendOurs? Ours;
    public readonly PretendSwitches Switches = new();
    public readonly PretendRest Rest;
    public FakeSettings() => Rest = new(Switches);

    public void Set(ReadOnlySpan<byte> report)
    {
        if (report.Length != 64 || (byte)report[..8].ToArray().Sum(b => b) != 0xFF || report[0] is not (0x65 or 0x0A or 0x10 or 0x11 or 0x8F or 0xEB or 0x6B) && (report[0] != 0x6A || report[1] == 0xFF) && report[8..].ContainsAnyExcept((byte)0))
            throw new Exception($"Malformed: {Convert.ToHexString(report)}");
        buffer = report.ToArray();
        if (Busy > 0 && Busy-- > 0)
            return;
        switch (report[0])
        {
            case 0x8F:
                BitConverter.TryWriteBytes(buffer.AsSpan(1), Device);
                buffer[5] = buffer[6] = 0;
                BitConverter.TryWriteBytes(buffer.AsSpan(7), (ushort)Version);
                break;
            case 0x83: buffer[2] = Rate; break;
            case 0x03:
                Writes++;
                if (!Stubborn)
                    Rate = report[2];
                break;
            case var _ when PretendRest.Knows(buffer): Rest.Obey(buffer); break;
            case 0xEA: Groups?.Obey(buffer); break;
            case 0xEB when Ours is null: break;
            case 0xEB or 0x6B when Ours is not null: Ours.Obey(buffer); break;
            case 0x84 or 0xE5 or 0x65: Switches.Obey(buffer); break;
            case 0x6A when Groups is not null: Groups.Obey(buffer); break;
            default: throw new Exception($"The app sent {Convert.ToHexString(report)}");
        }
    }

    public byte[] Get() => [.. buffer];
    public void Dispose() { }
}
