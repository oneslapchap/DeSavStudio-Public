using System.Text.Json;

namespace GameFactory.Core;

public static class GamePlatform
{
    public const string Mobile = "mobile";
    public const string Web = "web";
    public const string Desktop = "desktop";

    public static string Validate(string? target) => target switch
    {
        null or Mobile => Mobile,
        Web => Web,
        Desktop => Desktop,
        _ => throw new InvalidDataException("Choose Mobile, Web browser or Desktop / Steam.")
    };

    // An absent field is the original mobile-first contract. Keep those
    // manifests byte-for-byte compatible with their saved repository history.
    public static string? Field(string platform) => Validate(platform) == Mobile ? null : platform;

    public static string Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("platform", out var value) ? Validate(value.GetString()) : Mobile;
    }

    public static string Label(string target) => Validate(target) switch
    {
        Web => "Web browser",
        Desktop => "Desktop / Steam",
        _ => "Mobile · Android and iOS"
    };

    public static string Description(string target) => Validate(target) switch
    {
        Web => "Keyboard, mouse and touch. Keep WebGL effects lightweight and the download small.",
        Desktop => "Keyboard and mouse first. Start with moderate graphics and allow higher detail on upgraded builds.",
        _ => "Touch first, with keyboard and mouse for desktop testing. Fit Pixel 9a and iPhone SE (2020)."
    };

    public static string Brief(string target) => Validate(target) switch
    {
        Web => "Design for a web browser with keyboard and mouse first. Support touch when present. " +
            "Reserve browser shortcuts. Make actions work with clicks, drags and unmodified gameplay keys. " +
            "Use compact assets, simple shaders, short load times and clear silhouettes for WebGL.",
        Desktop => "Design for computer play with keyboard and mouse. Aim for a desktop audience including Steam. " +
            "Use precise steering, readable keyboard cues and direct pointer actions. " +
            "Start with moderate detail in the prototype. Spend the extra graphics budget on upgrades. " +
            "Never require Steam services, a store account or an online connection to play.",
        _ => "Design for mobile first, including iPhone SE (2020) and Pixel 9a. " +
            "Use crisp, scalable, lightweight assets and high contrast. Keep moving targets easy to track and leave space for touch controls. " +
            "Prefer direct taps, drags and swipes. Use a few contextual buttons only when needed. " +
            "Keep mouse and keyboard equivalents for computer playtesting where they fit."
    };
}
