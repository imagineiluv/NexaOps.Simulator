using System.Text.Encodings.Web;
using System.Text.Json;

namespace NexaTestBench.Core;

/// <summary>파일에 적을 비밀번호를 암호화하고 푼다. 하지 못하면 null을 돌려준다.</summary>
public interface ISecretKeeper
{
    string? Seal(string secret);

    string? Open(string hidden);
}

/// <summary>사람이 바꾼 주소와 설정을 이 PC에 저장한다.</summary>
/// <remarks>프로필에 저장하지 않는다. 프로필을 다른 회사에 주어도 현장 주소가 따라가지 않게 하기 위해서다.</remarks>
/// <param name="path">저장할 파일.</param>
/// <param name="secrets">비밀번호를 암호화하는 방법. 없으면 비밀번호를 저장하지 않는다.</param>
public sealed class LinkChanges(string path, ISecretKeeper? secrets = null)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private Dictionary<string, Dictionary<string, string>> _changes = [];

    /// <summary>저장한 값을 읽는다. 읽지 못하면 까닭을 돌려주고 프로필의 값을 쓴다.</summary>
    public string? Load()
    {
        _changes = [];
        try
        {
            if (!File.Exists(path)) return null;
            var saved = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string?>?>>(File.ReadAllText(path)) ?? [];
            foreach ((string key, Dictionary<string, string?>? values) in saved)
                if (values is not null) _changes[key] = Opened(values.Where(item => item.Value is not null).ToDictionary(item => item.Key, item => item.Value!));
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return $"저장해 둔 연결 설정을 읽지 못해 프로필의 값을 씁니다. {error.Message}";
        }
    }

    /// <summary>저장한 값을 넣는다. 프로필에서 없어진 설정은 건너뛴다.</summary>
    public void Apply(LinkSetup setup)
    {
        if (setup.Role == LinkRole.None || !_changes.TryGetValue(setup.Key, out Dictionary<string, string>? values)) return;
        foreach ((string field, string value) in values) setup.Set(field, value);
    }

    /// <summary>바뀐 값을 저장한다. 저장하지 못하면 까닭을 돌려준다.</summary>
    public string? Save(LinkSetup setup)
    {
        IReadOnlyDictionary<string, string> changes = setup.Changes;
        if (changes.Count == 0)
        {
            if (!_changes.Remove(setup.Key)) return null;
        }
        else
        {
            if (_changes.TryGetValue(setup.Key, out Dictionary<string, string>? saved) && saved.Count == changes.Count && !saved.Except(changes).Any()) return null;
            _changes[setup.Key] = new Dictionary<string, string>(changes);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string written = path + ".new";
            File.WriteAllText(written, JsonSerializer.Serialize(_changes.ToDictionary(item => item.Key, item => Sealed(item.Value)), Options));
            File.Move(written, path, overwrite: true);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"연결 설정을 저장하지 못했습니다. {error.Message}";
        }
    }

    /// <summary>풀지 못한 비밀번호는 버린다. 사용자 이름은 남으므로 화면이 비밀번호를 다시 적으라고 한다.</summary>
    private Dictionary<string, string> Opened(Dictionary<string, string> values)
    {
        if (values.TryGetValue(LinkSetup.PasswordField, out string? hidden))
        {
            if (secrets?.Open(hidden) is string password) values[LinkSetup.PasswordField] = password;
            else values.Remove(LinkSetup.PasswordField);
        }

        return values;
    }

    private Dictionary<string, string> Sealed(Dictionary<string, string> values)
    {
        var written = new Dictionary<string, string>(values);
        if (written.Remove(LinkSetup.PasswordField, out string? password) && secrets?.Seal(password) is string hidden) written[LinkSetup.PasswordField] = hidden;
        return written;
    }
}
