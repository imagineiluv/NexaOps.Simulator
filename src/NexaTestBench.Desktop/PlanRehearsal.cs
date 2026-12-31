using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal enum RehearsalState { Ready, Playing, Paused, Breakpoint, End }

    /// <summary>Cursor-only offline plan rehearsal. No clock, link, execution engine, result or signal state.</summary>
    internal sealed class PlanRehearsal
    {
        private readonly HashSet<int> _breakpoints=new();
        public PlanRehearsal(ScenarioPlan plan)
        {
            Plan=plan;
            Rows=BenchViewModel.BuildRows(plan); // Explicitly no RunRecord.
        }
        public ScenarioPlan Plan {get;}
        public IReadOnlyList<PlanRow> Rows {get;}
        public int Position {get;private set;}=-1;
        public PlanRow? Current=>Position>=0&&Position<Rows.Count?Rows[Position]:null;
        public RehearsalState State {get;private set;}=RehearsalState.Ready;
        public bool HasBreakpoint(int index)=>_breakpoints.Contains(index);
        public int BreakpointCount=>_breakpoints.Count;
        public bool ToggleBreakpoint(int index)
        {
            if(!Plan.Visible.Contains(index))return false;
            if(!_breakpoints.Add(index))_breakpoints.Remove(index);
            return true;
        }
        public void ClearBreakpoints()=>_breakpoints.Clear();
        public bool Continue()
        {
            if(Position>=Rows.Count-1){State=RehearsalState.End;return false;}
            State=RehearsalState.Playing;return true;
        }
        public void Pause(){if(State==RehearsalState.Playing)State=RehearsalState.Paused;}
        public bool Tick()
        {
            if(State!=RehearsalState.Playing)return false;
            return Advance(true);
        }
        public bool Step()=>Advance(false);
        private bool Advance(bool playing)
        {
            if(Position>=Rows.Count-1){State=RehearsalState.End;return false;}
            Position++;
            State=HasBreakpoint(Current!.Index)?RehearsalState.Breakpoint:Position==Rows.Count-1?RehearsalState.End:
                playing?RehearsalState.Playing:RehearsalState.Paused;
            return true;
        }
        public bool Previous()
        {
            if(Position<0)return false;
            Position--;State=Position<0?RehearsalState.Ready:RehearsalState.Paused;return true;
        }
        public void Reset(){Position=-1;State=RehearsalState.Ready;}
    }
}
