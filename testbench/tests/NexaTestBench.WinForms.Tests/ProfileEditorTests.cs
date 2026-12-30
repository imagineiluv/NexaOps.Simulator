using System.Text.Json.Nodes;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

/// <summary>프로필 편집 창.</summary>
public sealed class ProfileEditorTests
{
    private const int Participants = 1, Modes = 2, Links = 3, Signals = 4, Messages = 5, Scenarios = 6, FirstSteps = 7, SecondSteps = 8;

    [Fact]
    public void A_change_is_checked_saved_and_opened()
    {
        string path = Temporary(Minimal());
        OnWindow(window =>
        {
            Assert.True(window.OpenProfile(path));
            window.RunEditor = editor =>
            {
                Show(editor);
                Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
                editor.Pick(Links, 0);
                Type(editor, "address", "어딘가");
                Assert.Contains("고칠 곳 1개 · 연결 설비 명령: ", editor.ProblemText, StringComparison.Ordinal);
                Assert.Contains("192.0.2.20:7000", editor.Fields.Field("address").Error, StringComparison.Ordinal);
                Assert.Equal(1, editor.Nav.Shown[Links].Problems);
                Assert.False(editor.Save(elsewhere: false));
                Assert.Contains("저장하지 않았습니다", editor.NoticeText, StringComparison.Ordinal);
                Assert.Equal(Minimal(), File.ReadAllText(path));

                Type(editor, "address", "198.51.100.5:7001");
                Type(editor, "options/접속 제한", "4");
                Assert.True(editor.Save(elsewhere: false));
                editor.Close();
            };
            Click(window, "프로필 편집");

            Profile profile = window.Plan!.Profile;
            Assert.Equal("198.51.100.5:7001", profile.Links[0].Address!.For(profile.Modes[0]));
            Assert.Equal(["응답 제한", "접속 제한"], profile.Links[0].OptionsFor(profile.Modes[0]).Select(option => option.Name));
            Assert.Equal(Minimal(), File.ReadAllText(path + ".bak"));
        });
    }

    [Fact]
    public void What_is_not_saved_waits_as_a_draft()
    {
        string link = LinkFile(), drafts = Path.Combine(Path.GetDirectoryName(link)!, "drafts");
        OnWindow(window =>
        {
            window.RunEditor = editor =>
            {
                Show(editor);
                Type(editor, "name", "고치던 이름");
                editor.Close();
            };
            window.EditProfile();
            Assert.Contains("초안으로 남겼습니다", window.NoticeText, StringComparison.Ordinal);
            Assert.Single(Directory.GetFiles(drafts));

            window.RunEditor = editor =>
            {
                Show(editor);
                Assert.Contains("이어서 엽니다", editor.NoticeText, StringComparison.Ordinal);
                Assert.Equal("고치던 이름", editor.Fields.Field("name").Value);
                Click(editor, "초안 버리기");
                Assert.False(editor.Draft.IsChanged);
                editor.Close();
            };
            window.EditProfile();
            Assert.Empty(Directory.GetFiles(drafts));
        }, link);
    }

    [Fact]
    public void A_long_text_is_shown_whole_and_the_line_being_typed_stays_in_sight() => OnWindow(window =>
    {
        window.RunEditor = editor =>
        {
            Show(editor);
            editor.Pick(FirstSteps, 0);
            TextFieldWidget box = All<TextFieldWidget>(editor.Fields.Field("text")).Single();
            int least = box.Height;
            foreach (int lines in new[] { 5, 40, 1 })
            {
                box.Focus();
                box.Text = string.Join("\r\n", Enumerable.Range(1, lines).Select(line => $"{line}번째 줄"));
                box.SelectionStart = box.TextLength;
                box.SelectedText = ".";
                Application.DoEvents();
                Assert.Equal(lines - 1, box.GetLineFromCharIndex(box.TextLength));
                // 첫 줄이 위쪽 테두리에 붙지 않는다.
                Assert.InRange(box.GetPositionFromCharIndex(0).Y, 6, 10);
                Point last = box.GetPositionFromCharIndex(box.TextLength - 1);
                Assert.True(last.Y + box.Font.Height <= box.ClientSize.Height, $"{lines}줄: 마지막 줄 {last}, 칸 {box.ClientSize}");
                Assert.True(editor.RectangleToScreen(editor.ClientRectangle).Contains(box.PointToScreen(new Point(last.X, last.Y + box.Font.Height))), $"{lines}줄: 적는 줄이 창 밖에 있습니다.");
            }

            Assert.Equal(least, box.Height);
            editor.Close();
        };
        window.EditProfile();
    });

    [Fact]
    public void A_long_value_takes_the_whole_line() => OnWindow(window =>
    {
        window.RunEditor = editor =>
        {
            Show(editor);
            editor.Size = editor.MinimumSize;
            editor.Pick(FirstSteps, 3);
            InputField kept = editor.Fields.Field("items/MCMD"), wide = editor.Fields.Field("items/ONLACK");
            Assert.True(wide.Width > kept.Width * 3 / 2, $"{wide.Width}, {kept.Width}");
            TextFieldWidget text = All<TextFieldWidget>(wide).Single();
            Assert.True(TextRenderer.MeasureText(text.Text, text.Font).Width <= text.ClientSize.Width, text.Text);
            editor.Close();
        };
        window.EditProfile();
    });

    [Fact]
    public void An_included_profile_is_saved_as_a_copy()
    {
        string folder = Directory.CreateTempSubdirectory("nexatestbench-").FullName, bundled = Path.Combine(AppContext.BaseDirectory, "profiles");
        OnWindow(window => OnEditor(window, editor =>
        {
            string before = File.ReadAllText(Path.Combine(bundled, "indexer.json"));
            Type(editor, "name", "고친 이름");
            editor.ChoosePath = name => Path.Combine(bundled, name);
            Assert.False(editor.Save(elsewhere: false));
            Assert.Contains("함께 설치된", editor.NoticeText, StringComparison.Ordinal);
            editor.ChoosePath = name => Path.Combine(folder, name);
            Assert.True(editor.Save(elsewhere: false));
            Assert.Equal(before, File.ReadAllText(Path.Combine(bundled, "indexer.json")));
            Assert.Single(Directory.GetFiles(folder));
        }));
    }

    [Fact]
    public void A_file_changed_elsewhere_is_overwritten_only_after_asking()
    {
        string path = Temporary(Minimal());
        OnWindow(window =>
        {
            window.OpenProfile(path);
            OnEditor(window, editor =>
            {
                Type(editor, "name", "여기서");
                File.WriteAllText(path, Minimal().Replace("내 CIM", "밖에서", StringComparison.Ordinal));
                int asked = 0;
                editor.Ask = _ => ++asked > 1;
                Assert.False(editor.Save(elsewhere: false));
                Assert.Contains("밖에서", File.ReadAllText(path), StringComparison.Ordinal);
                Assert.True(editor.Save(elsewhere: false));
                Assert.Contains("밖에서", File.ReadAllText(path + ".bak"), StringComparison.Ordinal);
                Assert.True(editor.Save(elsewhere: false));
                Assert.Equal(2, asked);
            });
        });
    }

    [Fact]
    public void A_new_profile_starts_from_the_example_with_its_own_id()
    {
        string folder = Directory.CreateTempSubdirectory("nexatestbench-").FullName;
        OnWindow(window =>
        {
            window.RunEditor = editor =>
            {
                Show(editor);
                editor.Ask = _ => true;
                editor.ChoosePath = name => Path.Combine(folder, name);
                Click(editor, "새로 만들기");
                Assert.Equal(("새 프로필", "my-cim-2"), (editor.Fields.Field("name").Value, editor.Fields.Field("id").Value));
                Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
                Assert.True(editor.Save(elsewhere: false));
                editor.Close();
            };
            window.EditProfile();
            Assert.Equal(("my-cim-2", "새 프로필"), (window.Plan!.Profile.Id, window.Plan.Profile.Name));
            Assert.Equal("my-cim-2.scenario.json", Path.GetFileName(Assert.Single(Directory.GetFiles(folder))));
        });
    }

    [Fact]
    public void A_new_profile_left_unsaved_can_be_continued_or_thrown_away()
    {
        string link = LinkFile(), draft = Path.Combine(Path.GetDirectoryName(link)!, "drafts", "_new.json");
        OnWindow(window =>
        {
            window.RunEditor = editor =>
            {
                Show(editor);
                editor.Ask = _ => true;
                Click(editor, "새로 만들기");
                Type(editor, "name", "만들던 것");
                editor.Close();
            };
            window.EditProfile();
            Assert.Contains("새로 만들기를 누르면", window.NoticeText, StringComparison.Ordinal);
            Assert.True(File.Exists(draft));

            window.RunEditor = editor =>
            {
                Show(editor);
                editor.Ask = _ => true;
                Assert.False(editor.IsNew);
                Click(editor, "새로 만들기");
                Assert.Equal("만들던 것", editor.Fields.Field("name").Value);
                Assert.True(File.Exists(draft));
                Click(editor, "초안 버리기");
                Assert.Equal("NexaMachine.Indexer", editor.Fields.Field("name").Value);
                editor.Close();
            };
            window.EditProfile();
            Assert.False(File.Exists(draft));
        }, link);
    }

    [Theory]
    [InlineData("참여자가 participants에 없습니다(eqp).", "참여자가 참여자 목록에 없습니다(eqp).")]
    [InlineData("link를 적으세요(link).", "쓸 연결을 적으세요(link).")]
    public void Names_from_the_file_are_shown_as_on_the_screen(string text, string expected) =>
        Assert.Equal(expected, EditorText.Of(new DraftProblem(text, "여기", null, -1, -1, null)));

    [Fact]
    public void Signals_to_read_before_sending_are_chosen_and_follow_the_name() => OnMinimal(editor =>
    {
        editor.Pick(Signals, 1);
        Safety(editor, on: true);
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
        Settle(editor, "id", "Permit");
        Assert.Equal("[\"Permit\"]", Json(editor.Draft.Root["safetyOn"]));
        Safety(editor, on: false);
        Assert.Null(editor.Draft.Root["safetyOn"]);

        // 테스터가 켜는 신호를 안전 신호로 고르면 저장할 수 없다.
        editor.Pick(Signals, 0);
        Safety(editor, on: true);
        Assert.NotEqual("고칠 곳이 없습니다.", editor.ProblemText);
    });

    [Fact]
    public void Names_are_changed_everywhere_and_can_be_taken_back() => OnMinimal(editor =>
    {
        editor.Pick(Signals, 1);
        Settle(editor, "id", "LoadRequest");
        Assert.Contains("이미 쓰는 이름", editor.Fields.Field("id").Error, StringComparison.Ordinal);
        // 받을 수 없는 이름이 남아 있으면 다른 것으로 옮기지 않는다.
        editor.Pick(Participants, 0);
        Assert.Equal((Signals, 1), (editor.Nav.Current, editor.Items.Current));

        Settle(editor, "id", "Ready");
        Assert.Equal("Ready", editor.Items.Shown[1].Name);
        Assert.Equal("Ready", ProfileDraft.TextOf(editor.Draft.StepsOf(1)[1], "sig"));
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
        Click(editor, "되돌리기");
        Assert.Equal("LoadReady", editor.Fields.Field("id").Value);
        Assert.False(editor.Draft.IsChanged);
    });

    [Fact]
    public void Items_are_added_moved_and_removed() => OnMinimal(editor =>
    {
        editor.Pick(Participants, 0);
        Click(editor, "추가");
        Assert.Equal((3, 2), (editor.Items.Shown.Count, editor.Items.Current));
        Click(editor, "위로");
        Assert.Equal("새 참여자", editor.Items.Shown[1].Name);
        Click(editor, "삭제");
        Assert.Equal(["CIM", "설비"], editor.Items.Shown.Select(row => row.Name));
        Assert.Contains("지웠습니다", editor.NoticeText, StringComparison.Ordinal);

        // 쓰는 곳이 있는 참여자를 지우면 고칠 곳으로 나오고, 그곳으로 갈 수 있다.
        editor.Pick(Participants, 1);
        Click(editor, "삭제");
        Assert.True(editor.Nav.Shown[Modes].Problems > 0);
        Assert.False(editor.Save(elsewhere: false));
        Assert.NotEqual(Participants, editor.Nav.Current);
    });

    [Fact]
    public void Turning_off_the_caution_is_explained() => OnMinimal(editor =>
    {
        editor.Pick(Modes, 0);
        Assert.Equal("설비가 실제로 움직일 수 있습니다.", editor.Fields.Field("caution").Value);
        CheckWidget caution = All<CheckWidget>(editor.Fields).Single(check => check.Text.StartsWith("실제 설비에", StringComparison.Ordinal));
        caution.Checked = false;
        Application.DoEvents();
        // 칸의 폭에 따라 어디서든 줄이 바뀔 수 있다.
        Assert.Contains("실제 설비를 시험하는 방식이면", string.Join('|', All<StatusTextWidget>(editor.Fields).Select(text => text.Text.ReplaceLineEndings(" "))), StringComparison.Ordinal);
        Assert.Equal("false", editor.Draft.Root["modes"]![0]!["caution"]!.ToJsonString());
    });

    [Fact]
    public void Changing_the_kind_drops_what_the_new_kind_does_not_use() => OnMinimal(editor =>
    {
        editor.Pick(Links, 0);
        SelectWidget kind = All<SelectWidget>(editor.Fields.Field("kind")).Single();
        kind.SelectedIndex = kind.Items.IndexOf("MQTT");
        Application.DoEvents();
        JsonNode link = editor.Draft.Root["links"]![0]!;
        Assert.Null(link["options"]);
        Assert.Equal("MQTT 중계 서버", editor.Fields.Field("via").Value);
        kind = All<SelectWidget>(editor.Fields.Field("kind")).Single();
        kind.SelectedIndex = kind.Items.IndexOf("Mitsubishi MC 3E");
        Application.DoEvents();
        Assert.Null(editor.Draft.Root["links"]![0]!["via"]);
        Assert.Equal(string.Empty, editor.Fields.Field("options/읽는 주기").Value);
    });

    /// <summary>파일을 열지 않고 메시지부터 시나리오까지 만들어 저장한다.</summary>
    [Fact]
    public void A_message_and_a_scenario_are_made_on_the_screen() => OnMinimal(editor =>
    {
        editor.Pick(Messages, 0);
        Click(editor, "추가");
        Type(editor, "title", "투입 지시");
        Settle(editor, "id", "LOAD");
        Settle(editor, "fields", "명령 번호\r\n포트\r\n로트");
        Application.DoEvents();
        Assert.Equal(["명령 번호", "포트", "로트"], All<CheckWidget>(editor.Fields.Field("vary")).Select(check => check.Text));

        editor.Pick(Scenarios, 1);
        Click(editor, "추가");
        Settle(editor, "id", "T3");
        Type(editor, "name", "투입 지시하기");
        int steps = editor.Nav.Shown.Count - 1;
        Assert.Equal("T3 투입 지시하기", editor.Nav.Shown[steps].Name);

        editor.Pick(steps, 0);
        Assert.True(editor.Nav.Shown[steps].Problems > 0);
        Choose(editor, "act", "메시지를 주고받기");
        Choose(editor, "msg", "투입 지시 (LOAD)");
        Assert.Equal(("CIM", "설비"), (Chosen(editor, "from"), Chosen(editor, "to")));
        Type(editor, "frame", "CMD-0001");
        Type(editor, "frame/1", "P01");
        Type(editor, "frame/2", "LOT-1|");
        Type(editor, "text", "CIM이 투입을 지시합니다.");
        Assert.Equal("CMD-0001|P01|LOT-1", editor.Draft.StepsOf(2)[0]["frame"]!["body"]!.ToString());

        Click(editor, "추가");
        Assert.Equal((2, 1), (editor.Items.Shown.Count, editor.Items.Current));
        Type(editor, "text", "포트에 넣습니다.");
        Type(editor, "ask", "글라스가 들어 있음");
        Settle(editor, "t", "곧");
        Assert.NotEmpty(editor.Fields.Field("t").Error);
        Settle(editor, "t", "2.5");
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
        Assert.True(editor.Save(elsewhere: false));
        Assert.Contains("\"t\": 2.5", File.ReadAllText(editor.SavedPath!), StringComparison.Ordinal);
    });

    [Fact]
    public void Every_kind_of_step_can_be_chosen_and_gone_back_from() => OnMinimal(editor =>
    {
        editor.Pick(SecondSteps, 2);
        string before = editor.Draft.Written;
        foreach (string act in (string[])["메시지를 주고받기", "신호를 켜거나 끄기", "다음 단계까지 기다리기", "켠 신호를 모두 끄기", "두 참여자 사이의 일 표시"])
        {
            Choose(editor, "act", act);
            Assert.Equal(act, Chosen(editor, "act"));
            // 모양이 틀리면 규칙까지 가지 못한다. 하는 일을 바꾸는 것만으로 쓸 수 없는 항목이 남으면 안 된다.
            Assert.DoesNotContain(editor.Draft.Check(), problem => problem.Text.Contains("함께 ", StringComparison.Ordinal) || problem.Text.Contains("쓰지 않는", StringComparison.Ordinal));
            Click(editor, "되돌리기");
            Assert.Equal(before, editor.Draft.Written);
        }
    });

    [Fact]
    public void Steps_follow_when_one_is_removed() => OnMinimal(editor =>
    {
        editor.Pick(SecondSteps, 1);
        Choose(editor, "since", "1. LoadRequest ON");
        Click(editor, "위로");
        Click(editor, "아래로");
        Assert.Equal("1. LoadRequest ON", Chosen(editor, "since"));
        editor.Pick(SecondSteps, 0);
        Click(editor, "삭제");
        Assert.Contains("구간 T1", editor.NoticeText, StringComparison.Ordinal);
        Assert.Equal("1. LoadReady ON", editor.Items.Shown[0].Name);
    });

    [Fact]
    public void Sections_of_the_signal_chart_count_steps_from_one() => OnMinimal(editor =>
    {
        editor.Pick(Scenarios, 1);
        Assert.Equal("T1 1 2", editor.Fields.Field("timers").Value);
        Settle(editor, "timers", "T1 1 9");
        Assert.Contains("1부터 4까지", editor.Fields.Field("timers").Error, StringComparison.Ordinal);
        Settle(editor, "timers", "T1 1 2\r\n준비 확인 2 3");
        Assert.Equal("[[\"T1\",0,1],[\"준비 확인\",1,2]]", Json(editor.Draft.Root["scenarios"]![1]!["timers"]));
    });

    [Fact]
    public void A_problem_in_a_step_leads_to_its_field() => OnMinimal(editor =>
    {
        editor.Pick(Messages, 0);
        Settle(editor, "fields", "명령 번호\r\n포트\r\n로트");
        Application.DoEvents();
        Click(editor, "고칠 곳으로 가기");
        Assert.Equal((FirstSteps, 0), (editor.Nav.Current, editor.Items.Current));
        Assert.Contains("본문이 2칸입니다", editor.Fields.Field("frame").Error, StringComparison.Ordinal);
        Type(editor, "frame/2", "LOT-1");
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
    });

    [Fact]
    public void A_value_is_written_for_each_mode_and_joined_again() => OnWindow(window => OnEditor(window, editor =>
    {
        editor.Pick(FirstSteps, 0);
        Assert.Equal((string.Empty, "3초"), (editor.Fields.Field("limit/all").Value, editor.Fields.Field("limit/vendor").Value));
        Type(editor, "limit/vendor", "3");
        Assert.Contains("제한 시간을 읽을 수 없습니다", editor.Fields.Field("limit/vendor").Error, StringComparison.Ordinal);
        Assert.Empty(editor.Fields.Field("limit/all").Error);
        Type(editor, "limit/vendor", "4초");
        Type(editor, "limit/all", "2초");
        Assert.Equal("""{"all":"2초","vendor":"4초"}""", Json(editor.Draft.StepsOf(0)[0]["limit"]));

        // 판정 방법을 나누면 방식마다 같은 값에서 시작한다.
        Turn(editor, "differ", "판정 방법", on: true);
        Assert.Equal(("테스터가 판정", "테스터가 판정"), (Chosen(editor, "check/all"), Chosen(editor, "check/vendor")));
        Choose(editor, "check/vendor", "저절로 정함");
        Assert.Equal("""{"all":"auto"}""", Json(editor.Draft.StepsOf(0)[0]["check"]));

        Turn(editor, "differ", "제한 시간", on: false);
        Assert.Equal("2초", editor.Fields.Field("limit").Value);
        Assert.Contains("통합 시험에 적은 값으로 맞췄습니다", editor.NoticeText, StringComparison.Ordinal);
        Click(editor, "되돌리기");
        Assert.Equal("4초", editor.Fields.Field("limit/vendor").Value);
    }));

    [Fact]
    public void Nothing_written_for_any_mode_is_a_problem() => OnWindow(window => OnEditor(window, editor =>
    {
        editor.Pick(Scenarios, 1);
        Type(editor, "prep/vendor", string.Empty);
        Assert.Contains("시험 방식 하나 이상에 적거나", editor.Fields.Field("prep/all").Error, StringComparison.Ordinal);
        Turn(editor, "differ", "시작하기 전에 할 일", on: false);
        Assert.Null(editor.Draft.Root["scenarios"]![1]!["prep"]);
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
    }));

    [Fact]
    public void A_link_is_set_for_each_mode() => OnWindow(window => OnEditor(window, editor =>
    {
        editor.Pick(Links, 0);
        Type(editor, "address/vendor", "어딘가");
        Assert.NotEmpty(editor.Fields.Field("address/vendor").Error);
        Assert.Empty(editor.Fields.Field("address/all").Error);
        Type(editor, "address/vendor", "198.51.100.5:7000");
        Type(editor, "options/all/접속 제한", "9");
        Settle(editor, "match/all", "eqp.host");
        Assert.Contains("=로 나눠", editor.Fields.Field("match/all").Error, StringComparison.Ordinal);
        Settle(editor, "match/all", "eqp.host = {host}");
        JsonNode link = editor.Draft.Root["links"]![0]!;
        Assert.Equal("""{"all":[["접속 제한","9","초"]],"vendor":[["접속 제한","3","초"],["응답 제한","3","초"]]}""", Json(link["options"]));
        Assert.Equal("""{"all":[["eqp.host","{host}"]]}""", Json(link["match"]));
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
    }));

    [Fact]
    public void What_the_tester_looks_at_is_chosen() => OnWindow(window => OnEditor(window, editor =>
    {
        editor.Pick(FirstSteps, 0);
        Assert.Equal("설비 명령", Chosen(editor, "see/open"));
        Turn(editor, "see", "연결됨", on: false);
        Assert.Null(editor.Draft.StepsOf(0)[0]["see"]);
        Assert.Contains("테스터가 볼 것에서 고르거나", editor.Fields.Field("see").Error, StringComparison.Ordinal);

        Turn(editor, "see", "신호가 켜짐", on: true);
        Assert.NotEmpty(editor.Fields.Field("see").Error);
        Turn(editor, "see/on", "Alive", on: true);
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
        // 하나만 켜고 고르지 않으면 파일의 규칙에는 맞아도 보지 않는 것이 된다.
        Turn(editor, "see", "신호가 꺼짐", on: true);
        Assert.Contains("하나 이상", editor.Fields.Field("see").Error, StringComparison.Ordinal);
        Turn(editor, "see", "신호가 꺼짐", on: false);

        Turn(editor, "see", "받은 메시지의 수", on: true);
        Settle(editor, "see/count", "없음 1");
        Assert.Contains("RGET", editor.Fields.Field("see/count").Error, StringComparison.Ordinal);
        Settle(editor, "see/count", "RGET 1\r\nRCAN 0");
        Settle(editor, "see/for", "2.5");
        Assert.Equal("""{"on":["Alive"],"count":{"RGET":1,"RCAN":0},"for":2.5}""", Json(editor.Draft.StepsOf(0)[0]["see"]));
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
    }));

    /// <summary>파일을 열지 않고 SECS 메시지를 만들어 단계에서 쓴다.</summary>
    [Fact]
    public void A_secs_message_is_made_on_the_screen() => OnWindow(window => OnEditor(window, editor =>
    {
        editor.Pick(Messages, 6);
        Click(editor, "추가");
        Type(editor, "title", "시각 맞추기");
        Choose(editor, "kind", "SECS");
        Assert.Contains("S6F13처럼", editor.Fields.Field("id").Error, StringComparison.Ordinal);
        Settle(editor, "id", "S2F31");
        Settle(editor, "body", "L\r\n  TIME:A14\r\n  ZONE:U9");
        Assert.Contains("3번째 줄", editor.Fields.Field("body").Error, StringComparison.Ordinal);
        Settle(editor, "body", "L\r\n  TIME:A14\r\n  ZONE:U1");
        Application.DoEvents();
        Assert.Equal(["TIME", "ZONE"], All<CheckWidget>(editor.Fields.Field("vary")).Select(check => check.Text));

        // 온라인 요청 단계의 메시지를 새것으로 바꾼다.
        editor.Pick(FirstSteps, 2);
        Choose(editor, "msg", "시각 맞추기 (S2F31)");
        Type(editor, "items/ZONE", "아홉");
        Assert.Contains("U1 형식", editor.Fields.Field("items/ZONE").Error, StringComparison.Ordinal);
        Type(editor, "items/ZONE", "9 (한국) | 0");
        Type(editor, "items/TIME", "20261223120000");
        Assert.Equal("""[["TIME","20261223120000"],["ZONE","9 (한국)","0"]]""", Json(editor.Draft.StepsOf(0)[2]["items"]));
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
        Assert.Equal("9 (한국) | 0", editor.Fields.Field("items/ZONE").Value);
    }));

    [Fact]
    public void An_answer_to_requests_outside_the_scenario_is_made_on_the_screen() => OnWindow(window => OnEditor(window, editor =>
    {
        editor.Pick(Messages, 6);
        Click(editor, "추가");
        Type(editor, "title", "알람 확인");
        Choose(editor, "kind", "SECS");
        Settle(editor, "id", "S5F2");
        Settle(editor, "body", "ACKC5:B");
        Application.DoEvents();
        JsonNode Made() => editor.Draft.ItemsOf(DraftList.Messages).Single(item => item.Id == "S5F2").Node!;
        Assert.Null(Made()["answer"]);
        TurnAnswer(on: true);
        Type(editor, "answer/ACKC5", "300");
        Assert.Contains("B 형식", editor.Fields.Field("answer/ACKC5").Error, StringComparison.Ordinal);
        Type(editor, "answer/ACKC5", "0");
        Assert.Equal("""[["ACKC5","0"]]""", Json(Made()["answer"]));
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);

        // 답이 아닌 이름으로 바꾸면 끄라고 알린다.
        Settle(editor, "id", "S5F3");
        Application.DoEvents();
        Assert.Contains(All<StatusTextWidget>(editor.Fields), text => text.Visible && text.Text.Contains("저절로 답하기는 답인 메시지에서만 켭니다", StringComparison.Ordinal));
        TurnAnswer(on: false);
        Assert.DoesNotContain(All<CheckWidget>(editor.Fields), IsAnswer);
        Assert.Null(editor.Draft.ItemsOf(DraftList.Messages).Single(item => item.Id == "S5F3").Node!["answer"]);
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);

        static bool IsAnswer(CheckWidget check) => check.Visible && check.Text == "시나리오에 없는 요청에 저절로 답하기";
        void TurnAnswer(bool on)
        {
            All<CheckWidget>(editor.Fields).Single(IsAnswer).Checked = on;
            Application.DoEvents();
        }
    }));

    [Fact]
    public void A_json_message_is_edited_as_json() => OnWindow(window =>
    {
        Assert.True(window.OpenProfile(Path.Combine(AppContext.BaseDirectory, "profiles", "sample-conveyor.json")));
        OnEditor(window, editor =>
        {
            editor.Pick(Messages, 0);
            Assert.Equal("move", editor.Fields.Field("topic").Value);
            Assert.Equal(["moveId", "from", "to"], All<CheckWidget>(editor.Fields.Field("vary")).Select(check => check.Text));
            All<CheckWidget>(editor.Fields.Field("key")).First().Checked = true;
            Assert.Equal("""["moveId"]""", Json(editor.Draft.ItemsOf(DraftList.Messages)[0].Node!["key"]));

            editor.Pick(FirstSteps, 3);
            Settle(editor, "json", "{\r\n  \"moveId\": \"MV-01\"\r\n  \"accepted\": true\r\n}");
            Assert.Contains("3번째 줄", editor.Fields.Field("json").Error, StringComparison.Ordinal);
            Settle(editor, "json", "{\"moveId\": \"MV-01\", \"accepted\": true, \"많음\": [1.50, {\"안\": null}]}");
            Assert.Equal("""{"moveId":"MV-01","accepted":true,"많음":[1.50,{"안":null}]}""", Json(editor.Draft.StepsOf(0)[3]["json"]));
            Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
            Settle(editor, "json", string.Empty);
            Assert.Contains("내용을 적으세요", editor.Fields.Field("json").Error, StringComparison.Ordinal);
        });
    });

    [Fact]
    public void Json_messages_are_counted_once_they_can_be_told_apart() => OnWindow(window =>
    {
        Assert.True(window.OpenProfile(Path.Combine(AppContext.BaseDirectory, "profiles", "sample-conveyor.json")));
        OnEditor(window, editor =>
        {
            editor.Pick(FirstSteps, 7);
            Assert.Equal("MOVE_ACK 1\r\nMOVE_DONE 1", editor.Fields.Field("see/count").Value);
            Settle(editor, "see/count", "MOVE 0");
            Assert.Contains("시나리오에도 없어 어떻게 오는지 알 수 없습니다(MOVE)", editor.Fields.Field("see").Error, StringComparison.Ordinal);
            Settle(editor, "see/count", "MOVE_DONE 1");
            Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);

            // 두 메시지의 토픽이 같으면 구별할 값을 골라야 셀 수 있다.
            editor.Pick(Messages, 2);
            Type(editor, "topic", "move/ack");
            Assert.NotEqual("고칠 곳이 없습니다.", editor.ProblemText);
            All<CheckWidget>(editor.Fields.Field("key")).Single(check => check.Text == "at").Checked = true;
            Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
        });
    });

    [Fact]
    public void A_message_that_may_come_early_is_marked() => OnMinimal(editor =>
    {
        editor.Pick(SecondSteps, 1);
        CheckWidget early = All<CheckWidget>(editor.Fields).Single(check => check.Visible && check.Text.StartsWith("앞 단계보다 먼저", StringComparison.Ordinal));
        early.Checked = true;
        Assert.True(ProfileDraft.FlagOf(editor.Draft.StepsOf(1)[1], "early"));
        Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
        early.Checked = false;
        Assert.False(editor.Draft.IsChanged);
    });

    /// <summary>모든 화면과 항목을 차례로 연다. 단계가 많은 프로필은 오래 걸리므로 화면을 <paramref name="parts"/>묶음으로 나눈다.</summary>
    [Theory]
    [InlineData("indexer", 1, 4)]
    [InlineData("indexer", 2, 4)]
    [InlineData("indexer", 3, 4)]
    [InlineData("indexer", 4, 4)]
    [InlineData("sample-conveyor", 1, 1)]
    [InlineData("sample-minimal", 1, 1)]
    public void Looking_through_every_page_changes_nothing(string name, int part, int parts) => OnWindow(window =>
    {
        Assert.True(window.OpenProfile(Path.Combine(AppContext.BaseDirectory, "profiles", name + ".json")));
        OnEditor(window, editor =>
        {
            int pages = editor.Nav.Shown.Count, end = pages * part / parts;
            for (int page = pages * (part - 1) / parts; page < end; page++)
            {
                editor.Pick(page, 0);
                for (int item = 0; page > 0 && item < editor.Items.Shown.Count; item++) editor.Pick(page, item);
            }

            Assert.False(editor.Draft.IsChanged);
            Assert.Equal("고칠 곳이 없습니다.", editor.ProblemText);
        });
    });

    [Fact]
    public void A_connected_profile_is_not_edited() => OnWindow(window =>
    {
        window.RunEditor = _ => Assert.Fail("연결된 동안에는 열리지 않아야 합니다.");
        window.Desk.Connect(window.Desk.ItemsOf(window.Plan!.Profile, window.Plan.Mode).First(item => item.Setup.Role != LinkRole.None));
        window.EditProfile();
        Assert.Contains("연결을 모두 끊은 뒤", window.NoticeText, StringComparison.Ordinal);
    });

    private static void OnMinimal(Action<ProfileEditor> test)
    {
        string path = Temporary(Minimal());
        OnWindow(window =>
        {
            window.OpenProfile(path);
            OnEditor(window, test);
        });
    }

    private static void OnEditor(MainWindow window, Action<ProfileEditor> test)
    {
        bool ran = false;
        window.RunEditor = editor =>
        {
            Show(editor);
            test(editor);
            ran = true;
        };
        window.EditProfile();
        Assert.True(ran);
    }

    [Theory]
    [InlineData("indexer.json")]
    [InlineData("sample-conveyor.json")]
    public void Every_caption_fits_in_the_smallest_window(string profile)
    {
        OnWindow(window =>
        {
            Assert.True(window.OpenProfile(Path.Combine(AppContext.BaseDirectory, "profiles", profile)));
            window.RunEditor = editor =>
            {
                Show(editor);
                editor.Size = editor.MinimumSize;
                var cut = new HashSet<string>();
                int pages = 0;
                for (int page = 0; page < editor.Nav.Shown.Count; page++)
                {
                    editor.Pick(page, 0);
                    for (int item = 0; item < Math.Max(1, editor.Items.Shown.Count); item++, pages++)
                    {
                        editor.Pick(page, item);
                        Application.DoEvents();
                        foreach (Label caption in All<ContentFieldWidget>(editor.Fields).Where(field => field.Visible).Select(field => field.Caption))
                            if (TextRenderer.MeasureText(caption.Text, caption.Font, Size.Empty, TextFormatFlags.NoPadding).Width > caption.Width) cut.Add(caption.Text);
                    }
                }

                Assert.True(pages > 20, $"{pages}곳만 보았습니다.");
                Assert.Empty(cut);
                editor.Close();
            };
            window.EditProfile();
        });
    }

    private static void Type(ProfileEditor editor, string field, string text) => editor.Fields.Field(field).Value = text;

    private static void Choose(ProfileEditor editor, string field, string text)
    {
        SelectWidget select = All<SelectWidget>(editor.Fields.Field(field)).Single();
        int index = select.Items.IndexOf(text);
        Assert.True(index >= 0, $"{field}에 {text}이 없습니다.");
        select.SelectedIndex = index;
        Application.DoEvents();
    }

    private static string? Chosen(ProfileEditor editor, string field) => All<SelectWidget>(editor.Fields.Field(field)).Single().SelectedItem?.ToString();

    private static void Safety(ProfileEditor editor, bool on)
    {
        All<CheckWidget>(editor.Fields).Single(check => check.Visible && check.Text == "실제 설비에 보내기 직전마다 다시 읽어 ON인지 확인").Checked = on;
        Application.DoEvents();
    }

    private static void Turn(ProfileEditor editor, string field, string text, bool on)
    {
        All<CheckWidget>(editor.Fields.Field(field)).Single(check => check.Text == text).Checked = on;
        Application.DoEvents();
    }

    private static string Json(JsonNode? node) =>
        node!.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    /// <summary>글을 적고 칸을 떠난다.</summary>
    private static void Settle(ProfileEditor editor, string field, string text)
    {
        Type(editor, field, text);
        editor.Fields.CommitAll();
    }

    private static void Click(Control root, string text)
    {
        All<ButtonWidget>(root).Single(button => button.Visible && button.Text == text).PerformClick();
        Application.DoEvents();
    }

    private static string Minimal() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "profiles", "sample-minimal.json"));
}
