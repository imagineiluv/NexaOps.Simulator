using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls.Primitives;

namespace NexaTestBench.Desktop
{
    /// <summary>시나리오 카드의 SKIP 단추. 켜면 색이 찬 배지가 되어, 목록을 훑을 때 건너뛰는 시나리오가 보인다.</summary>
    public partial class SkipToggle:ToggleButton
    {
        public SkipToggle()=>InitializeComponent();
    }
}
