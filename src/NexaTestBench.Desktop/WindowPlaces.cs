using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>따로 뜨는 창의 크기와 위치. 창의 종류마다 하나씩, 주 창의 설정과 다른 파일에 둔다.</summary>
    internal sealed class WindowPlaces
    {
        public WindowPlaces(string folder)
        {
            _path = Path.Combine(folder,FileName);
        }

        internal const string FileName="windows-wpf.json";
        internal sealed record Place(double X,double Y,double Width,double Height,bool Maximized);

        private readonly string _path;

        /// <summary>창이 뜰 때 지난 자리로 옮기고, 닫을 때 기억한다. 주 창에서 열리지 않은 창에는 하지 않는다.</summary>
        internal static void Follow(Window window)
        {
            window.SourceInitialized+=(_,_)=>
            {
                if(!CanResize(window)||MainOf(window) is not { } main)return;
                var places=new WindowPlaces(main.Model.DataFolder);
                places.Restore(window);
                window.Closed+=(_,_)=>{if(places.Problem is { } problem)main.Model.ShowNotice(problem);};
                // 닫힌 뒤에는 자리를 읽을 수 없어 닫는 중에 적는다. 닫기를 그만두어도 다음에 다시 적는다.
                window.Closing+=(_,_)=>places.Keep(window);
            };
        }

        /// <summary>마지막으로 적지 못한 사유.</summary>
        internal string? Problem {get;private set;}

        internal static bool CanResize(Window window)=>window.SizeToContent==SizeToContent.Manual&&window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;

        internal static MainWindow? MainOf(Window window)
        {
            for(Window? owner=window.Owner;owner is not null;owner=owner.Owner)if(owner is MainWindow main)return main;
            return null;
        }

        internal void Restore(Window window)
        {
            if(!Load().TryGetValue(KeyOf(window),out var place))return;
            var screens=new Rect(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenTop,SystemParameters.VirtualScreenWidth,SystemParameters.VirtualScreenHeight);
            var size=Fit(new Size(place.Width,place.Height),new Size(window.MinWidth,window.MinHeight),SystemParameters.WorkArea.Size);
            // 크기를 바꾸면 가운데가 어긋나므로, 자리를 못 쓰는 때에도 연 창의 가운데로 다시 둔다.
            var at=Reachable(place,screens)?new Point(place.X,place.Y)
                :window.Owner is { } owner?new Point(window.Left+(window.Width-size.Width)/2,Math.Max(screens.Top,window.Top+(window.Height-size.Height)/2)):new Point(window.Left,window.Top);
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Width=size.Width;window.Height=size.Height;
            if(Bcl.IsFinite(at.X)&&Bcl.IsFinite(at.Y)){window.Left=at.X;window.Top=at.Y;}
            if(place.Maximized)window.WindowState=WindowState.Maximized;
        }

        internal void Keep(Window window)
        {
            var area=window.WindowState==WindowState.Normal?new Rect(window.Left,window.Top,window.Width,window.Height):window.RestoreBounds;
            if(area.IsEmpty||!IsPlace(new(area.X,area.Y,area.Width,area.Height,false)))return;
            var all=Load();
            all[KeyOf(window)]=new(area.X,area.Y,area.Width,area.Height,window.WindowState==WindowState.Maximized);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                Problem=ProfileFile.Save(_path,JsonSerializer.Serialize(all,new JsonSerializerOptions{WriteIndented=true}));
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){Problem=FileTrouble.Of(error,"다시 저장");}
        }

        /// <summary>제목 줄을 잡을 만큼 화면 안에 있는지. 모니터를 뺀 뒤에는 옛 자리가 화면 밖일 수 있다.</summary>
        internal static bool Reachable(Place place,Rect screens)
        {
            var bar=Rect.Intersect(screens,new Rect(place.X,place.Y,place.Width,32));
            return !bar.IsEmpty&&bar.Width>=Math.Min(place.Width,100)&&bar.Height>=16;
        }

        internal static Size Fit(Size wanted,Size least,Size room)=>
            new(Math.Min(Math.Max(wanted.Width,least.Width),room.Width),Math.Min(Math.Max(wanted.Height,least.Height),room.Height));

        private static string KeyOf(Window window)=>window.GetType().Name;

        private static bool IsPlace(Place? place)=>place is not null&&new[]{place.X,place.Y,place.Width,place.Height}.All(Bcl.IsFinite)&&place.Width>0&&place.Height>0;

        private Dictionary<string,Place> Load()
        {
            try
            {
                if(File.Exists(_path)&&JsonSerializer.Deserialize<Dictionary<string,Place>>(File.ReadAllText(_path)) is { } stored)
                    return stored.Where(pair=>IsPlace(pair.Value)).ToDictionary(pair=>pair.Key,pair=>pair.Value,StringComparer.Ordinal);
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){}
            return new(StringComparer.Ordinal);
        }
    }
}
