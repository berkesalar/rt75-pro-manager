namespace Rt75;

/// <summary>Which key of a group counts while several are held. The numbers are the firmware's (firmware/custom.c).</summary>
public enum SocdRule { LastPressed = 1, FirstPressed, Neither, Priority, Deepest }

/// <summary>Keys of which only one at a time counts as pressed.</summary>
public sealed class SocdGroup
{
    public SocdRule Rule { get; set; } = SocdRule.LastPressed;
    public Rgb Colour { get; set; }
    /// <summary>Places in Keys.All, in order of priority.</summary>
    public List<int> Keys { get; init; } = [];
}

/// <summary>The SOCD groups of one keyboard profile, as the keyboard stores them.</summary>
public sealed class SocdProfile
{
    public const int Size = 512;
    const int Head = 8, GroupHead = 5;
    static ReadOnlySpan<byte> Magic => "SCD1"u8;

    /// <summary>Colours for new groups.</summary>
    static readonly Rgb[] Palette = [.. new[] { 0x3D9BFF, 0xFF9F1C, 0x2ECC71, 0xFF5C8A, 0xB57BFF, 0xFFE14D, 0x2FD6D6, 0xFF6B4A, 0xA6E22E, 0xE6E6E6 }.Select(Rgb.Hex)];

    public bool On { get; set; } = true;
    public List<SocdGroup> Groups { get; init; } = [];

    /// <summary>The group a key is in, or -1.</summary>
    public int GroupOf(int key) => Groups.FindIndex(g => g.Keys.Contains(key));

    /// <summary>Adds an empty group in a colour that is not in use yet, as long as there is one.</summary>
    public void AddGroup() => Groups.Add(new()
    {
        Colour = Palette.Where(c => Groups.All(g => g.Colour != c)).Append(Palette[Groups.Count % Palette.Length]).First()
    });

    /// <summary>Why this cannot be saved, or null if it can.</summary>
    public string? Problem
    {
        get
        {
            int small = Groups.FindIndex(g => g.Keys.Count < 2);
            return small >= 0 ? $"Group {small + 1} needs at least 2 keys."
                : Groups.SelectMany(g => g.Keys).GroupBy(k => k).Any(k => k.Count() > 1) ? "A key is in more than one group." : null;
        }
    }

    public byte[] ToBytes()
    {
        if (Problem is { } problem)
            throw new InvalidOperationException(problem);
        var block = new byte[Size];
        Magic.CopyTo(block);
        block[4] = (byte)(On ? 1 : 0);
        int at = Head;
        foreach (var g in Groups)
        {
            (block[at], block[at + 1], block[at + 2], block[at + 3], block[at + 4]) = ((byte)g.Rule, (byte)g.Keys.Count, g.Colour.R, g.Colour.G, g.Colour.B);
            at += GroupHead;
            foreach (int key in g.Keys)
                block[at++] = (byte)Rt75.Keys.All[key].Slot;
        }
        BitConverter.TryWriteBytes(block.AsSpan(6), (ushort)(at - Head));
        return block;
    }

    /// <summary>How many of the bytes from the keyboard matter, from its first ones.</summary>
    public static int Length(ReadOnlySpan<byte> start) => start.StartsWith(Magic) ? Math.Min(Size, Head + BitConverter.ToUInt16(start[6..8])) : Head;

    /// <summary>Reads what the keyboard stores. Anything else than groups means that none were saved yet.</summary>
    public static SocdProfile FromBytes(ReadOnlySpan<byte> block)
    {
        var profile = new SocdProfile();
        if (!block.StartsWith(Magic))
            return profile;
        profile.On = block[4] != 0;
        int end = Length(block);
        for (int at = Head; at < end;)
        {
            int count = at + GroupHead <= end ? block[at + 1] : 0;
            var rule = (SocdRule)block[at];
            if (count == 0 || at + GroupHead + count > end || !Enum.IsDefined(rule))
                throw new KeyboardException("The keyboard holds SOCD groups that this app cannot read.");
            var group = new SocdGroup { Rule = rule, Colour = new(block[at + 2], block[at + 3], block[at + 4]) };
            foreach (byte slot in block.Slice(at + GroupHead, count))
                group.Keys.Add(Array.FindIndex(Rt75.Keys.All, k => k.Slot == slot) is >= 0 and var key ? key
                    : throw new KeyboardException("The keyboard holds SOCD groups that this app cannot read."));
            profile.Groups.Add(group);
            at += GroupHead + count;
        }
        return profile;
    }
}
