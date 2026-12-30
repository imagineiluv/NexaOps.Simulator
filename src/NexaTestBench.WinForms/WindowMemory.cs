using System.Text.Encodings.Web;
using System.Text.Json;

namespace NexaTestBench.WinForms;

/// <summary>다음에 켰을 때 그대로 이어 쓰게 이 PC에 남기는 화면 상태. 시험에 쓰는 값은 넣지 않는다.</summary>
internal sealed class WindowMemory
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string _path = string.Empty;

    public bool Dark { get; set; }

    /// <summary>마지막에 고른 프로그램의 id.</summary>
    public string? Program { get; set; }

    /// <summary>프로그램마다 마지막에 고른 시험 방식.</summary>
    public Dictionary<string, string> Modes { get; set; } = [];

    /// <summary>사람이 연 프로필 파일. 프로그램의 id로 찾는다.</summary>
    public Dictionary<string, string> Opened { get; set; } = [];

    /// <summary>최대화하지 않았을 때의 창 자리. 왼쪽, 위, 너비, 높이.</summary>
    public int[]? Place { get; set; }

    public bool Maximized { get; set; }

    /// <summary>읽지 못하면 처음 상태로 시작한다. 화면 상태뿐이라 알리지 않는다.</summary>
    public static WindowMemory Load(string path)
    {
        WindowMemory? memory = null;
        try
        {
            if (File.Exists(path)) memory = JsonSerializer.Deserialize<WindowMemory>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        memory ??= new WindowMemory();
        memory._path = path;
        memory.Modes ??= [];
        memory.Opened ??= [];
        return memory;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            string written = _path + ".new";
            File.WriteAllText(written, JsonSerializer.Serialize(this, Options));
            File.Move(written, _path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>창 자리가 지금 모니터에 보이면 돌려준다. 모니터를 떼었으면 null.</summary>
    public Rectangle? VisiblePlace() => Place is [int left, int top, int width, int height] && IsVisible(new Rectangle(left, top, width, height)) ? new Rectangle(left, top, width, height) : null;

    /// <summary>제목 줄을 잡아 옮길 수 있을 만큼 모니터에 들어왔는지 본다.</summary>
    public static bool IsVisible(Rectangle place)
    {
        var title = new Rectangle(place.X, place.Y, place.Width, 32);
        return Screen.AllScreens.Any(screen => Rectangle.Intersect(screen.WorkingArea, title) is { Width: >= 200, Height: >= 16 });
    }
}
