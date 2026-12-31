namespace MediaDevices.Internal;

partial class ProtocolHandler
{
    #region IPortableDeviceProperties

    public static string? SetFriendlyName(MediaDevice mediaDevice, string? value)
    {
        ThreadSafeWorkerException.ThrowIfNotInside();

        IPortableDeviceValues devInValues = ComHelper.CreateInstance<IPortableDeviceValues>();
        devInValues.SetStringValue(ref WPD.DEVICE_FRIENDLY_NAME, value!);
        
        int err = mediaDevice.deviceProperties!.SetValues(Item.RootId, devInValues, out IPortableDeviceValues _);
        MediaDeviceException.ThrowIfComError(err, nameof(IPortableDeviceProperties), nameof(IPortableDeviceProperties.SetValues));

        // reload mediaDevice values with new friendly name 
        err = mediaDevice.deviceProperties.GetValues(Item.RootId, null, out mediaDevice.deviceValues);
        MediaDeviceException.ThrowIfComError(err, nameof(IPortableDeviceProperties), nameof(IPortableDeviceProperties.GetValues));

        err = mediaDevice.deviceValues!.GetStringValue(ref WPD.DEVICE_FRIENDLY_NAME, out string name);
        MediaDeviceException.ThrowIfComError(err, nameof(IPortableDeviceValues), nameof(IPortableDeviceValues.GetStringValue));

        return name;
    }

    #endregion

    #region IPortableDeviceManager

    public static string? GetDeviceFriendlyName(IPortableDeviceManager portableDeviceManager, string deviceId)
    {
        // already in work loop
        ThreadSafeWorkerException.ThrowIfNotInside();

        int size = 256;
        nint mem = Marshal.AllocHGlobal(size * sizeof(char)) /* [수정] size는 글자 수다 */;
        int err = portableDeviceManager.GetDeviceFriendlyName(deviceId, mem, ref size);
        // [수정] 이름이 없는 기기는 오류를 돌려준다. 그 기기 하나 때문에 전체 검색이 실패하지 않게 한다.
        string? str = err < 0 ? null : Marshal.PtrToStringUni(mem);
        Marshal.FreeHGlobal(mem);
        return str;
    }

    public static string? GetDeviceDescription(IPortableDeviceManager portableDeviceManager, string deviceId)
    {
        // already in work loop
        ThreadSafeWorkerException.ThrowIfNotInside();

        int size = 256;
        nint mem = Marshal.AllocHGlobal(size * sizeof(char)) /* [수정] size는 글자 수다 */;
        int err = portableDeviceManager.GetDeviceDescription(deviceId, mem, ref size);
        // [수정] 이름이 없는 기기는 오류를 돌려준다. 그 기기 하나 때문에 전체 검색이 실패하지 않게 한다.
        string? str = err < 0 ? null : Marshal.PtrToStringUni(mem);
        Marshal.FreeHGlobal(mem);
        return str;
    }

    public static string? GetDeviceManufacturer(IPortableDeviceManager portableDeviceManager, string deviceId)
    {
        // already in work loop
        ThreadSafeWorkerException.ThrowIfNotInside();

        int size = 256;
        nint mem = Marshal.AllocHGlobal(size * sizeof(char)) /* [수정] size는 글자 수다 */;
        int err = portableDeviceManager.GetDeviceManufacturer(deviceId, mem, ref size);
        // [수정] 이름이 없는 기기는 오류를 돌려준다. 그 기기 하나 때문에 전체 검색이 실패하지 않게 한다.
        string? str = err < 0 ? null : Marshal.PtrToStringUni(mem);
        Marshal.FreeHGlobal(mem);
        return str;
    }

    #endregion
}
