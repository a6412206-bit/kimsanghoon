using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace IPhoneManager.App;

/// <summary>사진 연결이 준비됐는지와 관계없이, USB에 아이폰이 꽂혀 있는지 확인한다.</summary>
public static partial class UsbDevices
{
    private const uint FilterEnumerator = 0x1, FilterPresent = 0x100;

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetListSize(out uint length, string filter, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetList(string filter, [Out] char[] buffer, uint length, uint flags);

    // 애플 키보드 등은 빼고 아이폰·아이패드만 고른다.
    [GeneratedRegex("VID_05AC&PID_12[9A][0-9A-F]", RegexOptions.IgnoreCase)]
    private static partial Regex Mobile();

    [GeneratedRegex("VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase)]
    private static partial Regex AnyModel();

    public static IReadOnlyList<string> AppleMobile()
    {
        const uint flags = FilterEnumerator | FilterPresent;
        if (GetListSize(out var length, "USB", flags) != 0 || length == 0) return [];
        var buffer = new char[length];
        if (GetList("USB", buffer, length, flags) != 0) return [];
        return [.. new string(buffer).Split('\0').Select(id => Mobile().Match(id)).Where(m => m.Success).Select(m => m.Value.ToUpperInvariant()).Distinct()];
    }

    /// <summary>일련번호를 뺀 제조사·모델 번호.</summary>
    public static string Model(string deviceId) => AnyModel().Match(deviceId) is { Success: true } m ? m.Value.ToUpperInvariant() : "USB 번호 없음";
}
