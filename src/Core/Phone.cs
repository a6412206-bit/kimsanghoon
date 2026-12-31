namespace IPhoneManager.Core;

public sealed record PhoneInfo(string DeviceId, string Name);

/// <summary>연결된 아이폰.</summary>
public interface IPhone : IDisposable
{
    /// <summary>같은 아이폰이면 다시 꽂아도 같은 값.</summary>
    string Id { get; }
    string Name { get; }
    /// <exception cref="PhoneNotReadyException">잠겨 있거나 신뢰하지 않음</exception>
    /// <exception cref="PhoneDisconnectedException"/>
    IReadOnlyList<MediaFile> ListFiles(IProgress<int>? found, CancellationToken ct);
    /// <exception cref="PhoneReadException">이 파일만 읽을 수 없음</exception>
    /// <exception cref="PhoneDisconnectedException"/>
    Stream OpenRead(MediaFile file);
    byte[]? ReadThumbnail(MediaFile file);
    /// <summary>아이폰에 삭제를 요청한다. 실제로 사라졌는지는 <see cref="StillPresent"/>로 확인해야 한다.</summary>
    /// <exception cref="PhoneDeleteException">거부됐거나, 목록을 읽은 뒤 파일이 바뀜</exception>
    /// <exception cref="PhoneDisconnectedException"/>
    void Delete(MediaFile file);
    /// <summary>아이폰을 다시 읽어 아직 남아 있는 파일의 경로를 돌려준다. 확실히 읽지 못하면 예외를 던진다.</summary>
    IReadOnlySet<string> StillPresent(IReadOnlyList<MediaFile> files);
}

public interface IPhoneFinder
{
    IReadOnlyList<PhoneInfo> Find();
    IPhone Connect(PhoneInfo phone);
    /// <summary>아이폰이 보이지 않을 때 사용자가 할 일.</summary>
    string MissingHint();
    /// <summary>문제를 알릴 때 쓸 정보. 일련번호는 넣지 않는다.</summary>
    string Diagnose();
}

public sealed class PhoneNotReadyException(Exception? inner = null) : Exception("아이폰이 잠겨 있거나 이 컴퓨터를 아직 신뢰하지 않았습니다.", inner);
public sealed class PhoneDisconnectedException(Exception? inner = null) : Exception("아이폰 연결이 끊겼습니다.", inner);
public sealed class PhoneDeleteException(string message, Exception? inner = null) : Exception(message, inner);
public sealed class PhoneReadException(string message, Exception? inner = null) : Exception(message, inner);
