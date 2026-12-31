using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        public bool CanEditProfile=>CanChangeSelection && Profile is not null && !Profile.Profile.Modes
            .SelectMany(mode=>_desk.ItemsOf(Profile.Profile,mode)).Any(item=>item.Status.IsOpen);
        public bool CanCreateProfile=>CanChangeSelection && !Profiles.SelectMany(source=>source.Profile.Modes
            .SelectMany(mode=>_desk.ItemsOf(source.Profile,mode))).Any(item=>item.Status.IsOpen);
        internal ProfileEditWorkspace? Editor(bool fresh,bool blank=false)
        {
            if(!fresh && !CheckFreshProfile())return null;
            if(fresh?!CanCreateProfile:!CanEditProfile){Notice="연결과 시험을 종료한 뒤 편집하세요.";return null;}
            try
            {
                var source=Profile;
                string original=fresh?(blank?BlankProfileDraft:File.ReadAllText(Path.Combine(ProfileFolder,"sample-minimal.json"))):source!.Profile.Written;
                var workspace=new ProfileEditWorkspace(fresh?null:source!.Path,original,ProfileFolder,Path.Combine(_dataFolder,"drafts-wpf"),bound:fresh?null:source!.Profile,blankDraft:fresh&&blank);
                if(fresh)
                    workspace.Draft.Change(()=>{workspace.Draft.Root["id"]="profile-"+Guid.NewGuid().ToString("N")[..8];workspace.Draft.Root["name"]="새 프로필";});
                return workspace;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){Notice="프로필 편집 창 열기 실패: "+FileTrouble.Of(error,"다시 열기",reading:true);return null;}
        }
        // A blank draft is editable but cannot become a runtime Profile until required lists are completed.
        private const string BlankProfileDraft="{\"schema\":\"nexa-scenario/0.1\",\"id\":\"new\",\"name\":\"새 프로필\",\"version\":\"1\",\"participants\":[],\"modes\":[],\"links\":[],\"signals\":{},\"messages\":{},\"scenarios\":[]}";
        internal void ShowNotice(string text)=>Notice=text;
    }
}
