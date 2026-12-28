using Backend.Services.Settings;

namespace Backend.tests.Fixtures;

/// <summary>A second declared setting holding any text.</summary>
public sealed class TextSetting : Setting<string> {
    /// <summary>The name of the setting.</summary>
    public const string SettingName = "test.text";

    /// <inheritdoc />
    public override string Name => SettingName;

    /// <inheritdoc />
    public override string Description => "Any text.";

    /// <inheritdoc />
    protected override string Parse(object value) => value as string ?? throw new ArgumentException("The value must be text.");

    /// <inheritdoc />
    protected override Task Verify(string value) => Task.CompletedTask;
}
