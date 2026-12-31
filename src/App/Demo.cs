using ImageMagick;
using IPhoneManager.Core;

namespace IPhoneManager.App;

/// <summary>
/// --demo: 아이폰 없이 화면을 볼 때 쓰는 가상 아이폰.
/// --demo-unplug: 처음에는 잠겨 있고, 가져오는 중에 케이블이 뽑혔다가 6초 뒤 다시 꽂힌다.
/// </summary>
public sealed class DemoFinder(bool unplug) : IPhoneFinder
{
    private int _connects;
    private DateTime _backAt;

    public IReadOnlyList<PhoneInfo> Find() => DateTime.Now < _backAt ? [] : [new("demo", "시험용 iPhone")];

    public string MissingHint() => "연결하면 자동으로 사진과 영상을 불러옵니다.";
    public string Diagnose() => "시험용 실행입니다.";

    public IPhone Connect(PhoneInfo phone)
    {
        _connects++;
        if (unplug && _connects <= 3) throw new PhoneNotReadyException();
        var p = new SimulatedPhone(phone.DeviceId, phone.Name) { ReadDelay = TimeSpan.FromMilliseconds(60), Thumbnail = Picture };
        var random = new Random(7);
        for (var i = 1; i <= 180; i++)
        {
            var t = new DateTime(2026, 12, 28, 15, 0, 0).AddHours(-i * 9);
            var stem = $@"\Internal Storage\DCIM\{t:yyyyMM}__\IMG_{1000 - i:0000}";
            if (i % 5 == 0) p.AddBlank(stem + ".MOV", random.Next(10, 90) * 1024 * 1024, t);
            else p.AddBlank(stem + ".HEIC", random.Next(1500, 4000) * 1024, t);
            if (i % 7 == 1) p.AddBlank(stem + ".MOV", 3 * 1024 * 1024, t);
        }
        if (unplug && _connects == 4)
        {
            p.DisconnectAfterBytes = 40 * 1024 * 1024;
            p.Disconnected = () => _backAt = DateTime.Now.AddSeconds(6);
        }
        return p;
    }

    private static byte[] Picture(MediaFile f)
    {
        var hue = f.Name.Sum(c => c * 37) % 360;
        using var image = new MagickImage($"gradient:hsl({hue},60%,80%)-hsl({(hue + 40) % 360},50%,45%)",
            new MagickReadSettings { Width = 160, Height = 120 });
        return image.ToByteArray(MagickFormat.Jpeg);
    }
}
