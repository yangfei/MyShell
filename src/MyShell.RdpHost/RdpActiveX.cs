using System.ComponentModel;
using System.Windows.Forms;

namespace MyShell.RdpHost;

/// <summary>
/// 手动用 AxHost 包装 Windows 自带的远程桌面 ActiveX 控件：按 CLSID 创建，不依赖 MSTSCLib 互操作程序集。
/// 属性与方法通过 COM 晚绑定（dynamic / IDispatch）访问，控件版本不同也能用。
/// </summary>
internal sealed class RdpActiveXHost : AxHost
{
    public RdpActiveXHost(string clsid) : base(clsid) { }
}

/// <summary>找本机可用的远程桌面 ActiveX 控件：按常见 ProgID 试探，返回 ProgID 与 CLSID。</summary>
internal static class RdpActiveX
{
    /// <summary>按优先顺序试探的 ProgID：先试最常见的基础控件，再试各版本的远程桌面客户端控件。</summary>
    public static IReadOnlyList<string> CandidateProgIds { get; } =
    [
        "MsTscAx.MsTscAx",
        "MSTSCLib.MsRdpClient10NotSafeForScripting",
        "MSTSCLib.MsRdpClient9NotSafeForScripting",
        "MSTSCLib.MsRdpClient8NotSafeForScripting",
        "MSTSCLib.MsRdpClient7NotSafeForScripting",
        "MSTSCLib.MsRdpClient6NotSafeForScripting",
        "MSTSCLib.MsRdpClient",
        "MsTscAx.MsTscAx.13",
        "MsTscAx.MsTscAx.12",
        "MsTscAx.MsTscAx.11",
        "MsTscAx.MsTscAx.10",
    ];

    /// <summary>找到一个可用的控件返回 (ProgID, CLSID)；注册表里一个都没有时返回空。</summary>
    public static (string ProgId, string Clsid)? Find()
    {
        foreach (string progId in CandidateProgIds)
        {
            try
            {
                Type? type = Type.GetTypeFromProgID(progId, throwOnError: false);
                if (type is null || type.GUID == Guid.Empty) continue;
                return (progId, type.GUID.ToString("B"));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // 这个 ProgID 查不了就试下一个
            }
        }
        return null;
    }
}