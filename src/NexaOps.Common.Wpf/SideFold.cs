using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NexaFramework.Design.Wpf;

namespace NexaOps.Common.Wpf
{
    /// <summary>
    /// 메인 창의 옆 칸 접기. 창이 좁거나(<see cref="Narrow"/>) 옆 칸과 본문이 함께 들어가지 않으면 접고, 넓어지면 편다.
    /// 머리 줄의 단추로 사람이 접고 편 것은 창이 그 경계를 넘을 때까지 그대로 둔다.
    /// <para>
    /// 칸의 너비(Width)는 바꾸지 않는다. 옆 칸을 감추고 본문을 두 칸에 걸쳐 놓는 것은 창이 한다(<paramref name="changed"/>).
    /// 그래서 접은 채 닫아도 기억하는 너비가 그대로다.
    /// </para>
    /// </summary>
    public sealed class SideFold
    {
        /// <summary>창이 이보다 좁으면 두 칸이 들어가도 접어 본문의 표와 캔버스에 자리를 준다.</summary>
        public const double Narrow = 1000;

        /// <summary>창이 이보다 좁으면 머리 줄의 버전을 감춰 열어 둔 파일의 이름에 자리를 준다. 버전은 창 제목에도 있다.</summary>
        public const double VersionWidth = 1100;

        private readonly ColumnDefinition _side;
        private readonly ColumnDefinition _body;
        private readonly double _bodyWidth;
        private readonly double _maxSide;
        private readonly ButtonWidget _button;
        private readonly Action _changed;
        private double _width = double.PositiveInfinity;
        private bool? _asked;

        /// <param name="side">옆 칸. 같은 Grid의 별표(*) 칸이 본문이고, 그 MinWidth가 본문에 필요한 너비다.</param>
        /// <param name="button">접고 펴는 단추.</param>
        /// <param name="changed">접힘이 바뀌었을 때 보이고 감추는 일.</param>
        public SideFold(ColumnDefinition side, ButtonWidget button, Action changed)
        {
            _side = side ?? throw new ArgumentNullException(nameof(side));
            _button = button ?? throw new ArgumentNullException(nameof(button));
            _changed = changed ?? throw new ArgumentNullException(nameof(changed));
            _body = ((Grid)side.Parent).ColumnDefinitions.First(c => c.Width.IsStar);
            _bodyWidth = _body.MinWidth;
            _maxSide = side.MaxWidth;
            _button.Click += (s, e) => Toggle();
            Describe();
        }

        public bool IsFolded { get; private set; }

        private bool Fits => _width >= Math.Max(Narrow, _side.MinWidth + _bodyWidth);

        /// <summary>
        /// 창 안의 너비가 바뀌었다. 두 칸을 나눈 Grid는 넘치면 ActualWidth도 넘친 너비가 되므로 그 바깥 것의 너비를 준다.
        /// </summary>
        public void Resize(double width)
        {
            _width = width;
            Update();
        }

        /// <summary>옆 칸의 가장 좁은 너비를 바꾼다(그 안의 표에 칸이 늘었을 때).</summary>
        public void SetSideMinWidth(double width)
        {
            if (_side.MinWidth == width) return;
            var fitted = Fits;
            _side.MinWidth = width;
            Update(fitted);
        }

        public void Toggle()
        {
            _asked = !IsFolded;
            Update();
        }

        private bool _fitted = true;

        private void Update(bool? before = null)
        {
            if ((before ?? _fitted) != Fits) _asked = null; // 좁아지거나 넓어졌다. 그 너비에 맞게 다시 정한다.
            _fitted = Fits;

            // 한도만 바꾸므로 기억한 너비는 그대로고, 창을 키우면 돌아온다.
            _side.MaxWidth = Math.Max(_side.MinWidth, Math.Min(_maxSide, _width - _bodyWidth));
            var folded = _asked ?? !_fitted;
            // 접었거나 좁은데 펴 놓았으면 본문이 남는 너비를 쓴다. 그대로 두면 오른쪽이 창 밖으로 잘린다.
            _body.MinWidth = folded || !_fitted ? 0 : _bodyWidth;
            if (folded == IsFolded) return;
            IsFolded = folded;
            Describe();
            _changed();
        }

        private void Describe()
        {
            _button.ToolTip = IsFolded ? "옆 칸 펴기" : "옆 칸 접기";
            AutomationProperties.SetName(_button, (string)_button.ToolTip);
        }
    }
}
