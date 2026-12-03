namespace OpenGoTo.Core;

/// <summary>Facts about the app itself.</summary>
public static class AppInfo
{
    public const string ProjectUrl = "https://github.com/savagepanda/OpenGoTo";

    /// <summary>
    /// Sent with every web request. OpenStreetMap's tile policy (and good manners towards the other
    /// free services) asks for an agent that names the app and says where to find out about it.
    /// </summary>
    public const string UserAgent = "OpenGoTo/1.0 (+" + ProjectUrl + ")";
}
