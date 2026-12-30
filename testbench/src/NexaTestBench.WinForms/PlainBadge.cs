using NexaFramework.Design.WinForms;

namespace NexaTestBench.WinForms;

/// <summary>상태 배지. 화면 읽기 프로그램에는 배지의 글을 그대로 읽힌다.</summary>
/// <remarks>프레임워크의 배지는 영어로 상태를 붙여 읽으므로 이름 짓는 방법만 바꾼다.</remarks>
internal sealed class PlainBadge : StatusBadgeWidget
{
    protected override string BuildAccessibleName() => Text;
}
