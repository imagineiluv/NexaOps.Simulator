using Xunit;

// 창 시험은 한 번에 하나씩 돌린다. TableLayoutPanel은 행 높이를 계산할 때 프로세스에 하나뿐인 객체(.NET의 TableLayout.MinSizeProxy)에
// 값을 잠깐 담는다. 창 스레드가 둘이면 서로의 값을 덮어써, 드물게 어느 행의 높이가 1이 된다. 앱은 창 스레드가 하나라 생기지 않는다.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
