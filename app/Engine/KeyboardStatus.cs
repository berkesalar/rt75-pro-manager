namespace Rt75;

/// <summary>What the custom firmware tells since version 5, by cable and by radio (command EB in firmware/README.md). Asking does not keep the keyboard awake.</summary>
/// <param name="Battery">In percent; null while the keyboard does not know yet.</param>
/// <param name="Power">It gets power from a cable.</param>
/// <param name="Charging">And the battery is not full yet.</param>
/// <param name="Live">It shows the colours this app sends by radio.</param>
/// <param name="RadioRate">The polling rate also limits key presses by 2.4 GHz (since version 6).</param>
public sealed record KeyboardStatus(int? Battery, bool Power, bool Charging, bool Live, bool RadioRate)
{
    public const byte Command = 0xEB;
    const byte Done = 0xA5;

    /// <summary>Null if the answer is from older firmware, which leaves the question as it was.</summary>
    public static KeyboardStatus? Read(ReadOnlySpan<byte> answer) => answer[0] != Command || answer[2] != Done ? null
        : new(answer[3] is > 0 and <= 100 ? answer[3] : null, (answer[4] & 1) != 0, (answer[4] & 3) == 3, (answer[5] & 1) != 0, (answer[4] & 8) != 0);
}
