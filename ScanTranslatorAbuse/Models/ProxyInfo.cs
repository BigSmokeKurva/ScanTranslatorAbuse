using System.Net;

namespace ScanTranslatorAbuse.Models;

public class ProxyInfo
{
    public string ProxyString { get; set; } = "";
    public WebProxy WebProxy { get; set; } = null!;
    public bool IsAvailable { get; set; } = true;
    public bool IsRotate { get; set; } = false;
}
