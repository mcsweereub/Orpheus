#if DEBUG
using System.IO;
using System.Text.Json.Nodes;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

/// <summary>Checks of the pull requests, and the made-up ones that checks and captures show.</summary>
public static partial class DevTools
{
    static readonly (string Owner, string Name)[] SampleRepos = { ("someone", "Orpheus"), ("someone", "TheInformant"), ("someone", "gone") };

    static string SamplePr(int repo, int n, string title, string by, int day, string checks, bool draft = false, string review = "REVIEW_REQUIRED", string mergeable = "MERGEABLE") => new JsonObject
    {
        ["number"] = n, ["title"] = title, ["url"] = $"https://github.com/{SampleRepos[repo].Owner}/{SampleRepos[repo].Name}/pull/{n}", ["isDraft"] = draft,
        ["createdAt"] = $"2026-12-{day:00}T09:00:00Z", ["author"] = new JsonObject { ["login"] = by }, ["reviewDecision"] = review, ["mergeable"] = mergeable,
        ["commits"] = new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["commit"] = new JsonObject { ["statusCheckRollup"] = checks.Length > 0 ? new JsonObject { ["state"] = checks } : null } }) },
    }.ToJsonString();

    /// <summary>What gh prints: two repositories with pull requests, and one that has gone.</summary>
    static string SampleGraphql() =>
        "{\"data\":{\"r0\":{\"pullRequests\":{\"nodes\":[" + string.Join(",",
            SamplePr(0, 7, "Bump the WebView2 package", "dependabot", 20, "SUCCESS"),
            SamplePr(0, 8, "Make <b>the sidebar</b> narrower", "a-friend", 23, "FAILURE"),
            SamplePr(0, 9, "Try a new start page", "a-friend", 18, "", draft: true)) +
        "]}},\"r1\":{\"pullRequests\":{\"nodes\":[" + string.Join(",",
            SamplePr(1, 3, "Read accounts older than ten years, including the ones filed on paper", "another", 22, "PENDING"),
            SamplePr(1, 4, "Tidy the company page", "another", 21, "SUCCESS", review: "APPROVED"),
            SamplePr(1, 5, "Rename the sources", "another", 19, "ERROR", mergeable: "CONFLICTING")) +
        "]}},\"r2\":null},\"errors\":[{\"type\":\"NOT_FOUND\",\"path\":[\"r2\"]}]}";

    static void SamplePullRequests() => DashData.SetForTest("prs", PullRequests.Answer(1, SampleGraphql(), "", SampleRepos).ToJsonString());

    static void PullRequestTest(string dir, Action<bool, string> Check)
    {
        static string Config(string url) => "[core]\n\tbare = false\n[remote \"upstream\"]\n\turl = https://github.com/other/thing.git\n[remote \"origin\"]\r\n\turl = " + url + "\r\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n[branch \"main\"]\n\tremote = origin\n";
        foreach (var url in new[] { "https://github.com/someone/My.App_2", "https://github.com/someone/My.App_2.git", "https://someone@github.com/someone/My.App_2.git/", "git@github.com:someone/My.App_2.git", "ssh://git@github.com/someone/My.App_2.git" })
            Check(PullRequests.Remote(Config(url)) == ("someone", "My.App_2"), "remote read from " + url);
        foreach (var url in new[] { "https://gitlab.com/someone/app.git", "https://github.com.example.org/someone/app", "https://example.org/github.com/someone/app", "git@example.org:someone/app.git", @"C:\Code\app", "https://github.com/someone/a\"b", "https://github.com/someone/app/extra" })
            Check(PullRequests.Remote(Config(url)) == null, "not a GitHub remote: " + url);
        Check(PullRequests.Remote("[remote \"upstream\"]\n\turl = https://github.com/a/b\n") == null, "only origin counts");

        var root = Path.Combine(dir, "prs-repos");
        string Make(string path, string url)
        {
            var folder = Path.Combine(root, path);
            Directory.CreateDirectory(Path.Combine(folder, ".git"));
            File.WriteAllText(Path.Combine(folder, ".git", "config"), Config(url));
            return folder;
        }
        var own = Make("own", "https://github.com/someone/Orpheus");
        var module = Make(@"apps\gui", "https://github.com/someone/Gui");
        Make(@"apps\used-by-gui", "git@github.com:someone/Engine.git");
        Make(@"apps\copy", "https://github.com/Someone/gui.git");
        var tree = Path.Combine(root, "apps", "worktree");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Combine(tree, ".git"), "gitdir: ../gui/.git/worktrees/x");
        var found = string.Join(" ", PullRequests.Repos(own, new[] { module, @"\\server\share\app", "" }).Select(r => r.Name));
        Check(found.Equals("Orpheus Gui Engine", StringComparison.OrdinalIgnoreCase), "Orpheus, the modules and their neighbours, once each: " + found);

        var q = PullRequests.Query(SampleRepos);
        Check(q.Count(c => c == '{') == q.Count(c => c == '}') && q.Contains("r2:repository(owner:\"someone\",name:\"gone\")"), "one query asks about every repository");

        var a = PullRequests.Answer(1, SampleGraphql(), "gh: Could not resolve to a Repository", SampleRepos);
        var list = a["list"]!.AsArray().Select(p => p!).ToList();
        Check((string?)a["state"] == "ok" && (int?)a["repos"] == 3 && list.Count == 6, "a missing repository doesn't lose the others");
        Check(string.Join(",", list.Select(p => $"{p["n"]}")) == "8,3,4,7,5,9", "newest first");
        Check(string.Join(",", list.Select(p => $"{p["checks"]}")) == "fail,wait,pass,pass,fail,", "checks are pass, fail, wait or nothing");
        Check((bool)list[4]["conflict"]! && (bool)list[2]["approved"]! && (bool)list[5]["draft"]! && (string?)list[1]["repo"] == "TheInformant" && (long)list[0]["at"]! > 0, "conflicts, approval, drafts, project and date are kept");
        Check((string?)PullRequests.Answer(4, "", "To get started with GitHub CLI, please run:  gh auth login", SampleRepos)["state"] == "signin", "not signed in");
        Check((string?)PullRequests.Answer(1, "{\"message\":\"Bad credentials\"}", "gh: Bad credentials (HTTP 401)", SampleRepos)["state"] == "signin", "a sign-in that has run out");
        Check(((JsonArray)PullRequests.Answer(1, "{\"data\":{\"r0\":null},\"errors\":[{\"type\":\"NOT_FOUND\"}]}", "", SampleRepos)["list"]!).Count == 0, "no repository found is an empty list");
        foreach (var (output, what) in new[] { ("", "no connection"), ("{\"errors\":[{\"type\":\"RATE_LIMITED\"}]}", "a rate limit"), ("{\"data\":{\"r0\":null},\"errors\":[{\"type\":\"RATE_LIMITED\"}]}", "a rate limit with empty data"), ("<html>", "nonsense") })
        {
            bool threw = false;
            try { PullRequests.Answer(1, output, "error connecting to api.github.com", SampleRepos); }
            catch (System.Net.Http.HttpRequestException) { threw = true; }
            Check(threw, what + " keeps the last answer");
        }

        var opened = new List<string>();
        var was = PullRequests.Browser;
        PullRequests.Browser = opened.Add;
        var url7 = "https://github.com/someone/Orpheus/pull/7";
        Check(PullRequests.Open(a, url7) && !PullRequests.Open(a, url7 + "/files") && !PullRequests.Open(a, "https://example.org") && !PullRequests.Open(null, url7)
              && !PullRequests.Open(JsonNode.Parse("{\"list\":[{\"url\":\"file:///C:/x\"}]}"), "file:///C:/x") && opened.SequenceEqual(new[] { url7 }), "only a listed GitHub address is opened");
        PullRequests.Browser = was;
    }

    /// <summary>The panel and "Needs you" with the made-up pull requests, in the real page.</summary>
    static async Task PullRequestPageTest(MainWindow w, string dir, Views.Pages.DashView v, Action<bool, string> Check)
    {
        var opened = new List<string>();
        var was = PullRequests.Browser;
        PullRequests.Browser = opened.Add;
        try
        {
            Check(await v.TestScript("!cards.prs.hidden&&cards.prs.querySelectorAll('.pull').length===6&&cards.prs.querySelector('.r').textContent==='6 open'") == "true", "the Pull requests panel lists them");
            Check(await v.TestScript("cards.prs.querySelectorAll('.pull b').length===0&&cards.prs.textContent.includes('Make <b>the sidebar</b> narrower')") == "true", "titles are shown as text");
            var words = await v.TestScript("[...cards.prs.querySelectorAll('.pull .faint')].map(e=>e.textContent).join(' | ')");
            Check(new[] { "Checks failed", "Checks running", "Draft", "Approved", "Ready", "from Dependabot" }.All(words.Contains), "each says where it stands: " + words);
            await v.TestScript("cards.prs.scrollIntoView({block:'center'})");
            await Task.Delay(400);
            await v.TestPicture(Path.Combine(dir, "Prs.png"));
            await v.TestScript("cards.prs.querySelector('.pull button').click();send({t:'pr',url:'https://github.com/someone/Orpheus/pull/999'});send({t:'pr',url:'https://example.org/'});send({t:'prs'});scrollTo(0,0)");
            await Task.Delay(600);
            Check(opened.SequenceEqual(new[] { "https://github.com/someone/Orpheus/pull/8", PullRequests.AllUrl }), "only listed pull requests are opened: " + string.Join(" ", opened));
            Check(await v.TestScript("(()=>{const n=needs().filter(x=>x.pr),f=focusList().filter(x=>x.a==='5 pull requests to review');return n.length===4&&n[3].a==='2 more pull requests'&&f.length===1&&f[0].b==='Orpheus, TheInformant'})()") == "true", "Needs you has three and the rest counted, and the headline counts them once");
            var said = await v.TestScript("JSON.stringify(brief(true))");
            Check(said.Contains("Five pull requests are waiting.") && !said.Contains("sidebar"), "Claude is told only how many: " + said);
            // One on its own in the headline (this PC's own Night Shift jobs would come first, so they're set aside): whose update to what, then the whole title and the checks under it.
            await v.TestScript("window.__jobs=src.jobs;src.jobs={data:[]};window.__prs=src.prs;src.prs={data:{state:'ok',repos:1,list:[{repo:'TheInformant',n:7,title:'Bump the python-dependencies group across one directory with 14 updates, and read accounts older than ten years',by:'dependabot[bot]',checks:'pass',url:'https://github.com/someone/TheInformant/pull/7'}]}};__mods=loc.modules;loc.modules=[{id:'theinformant',name:'The Informant',state:'stopped',word:'Stopped'}];draw()");
            await Task.Delay(500);
            var one = await v.TestScript("(()=>{const c=cards.focus,t=c.querySelector('.prt');return [c.querySelector('.fh').textContent,c.querySelector('.prc').textContent,t.scrollHeight<=t.clientHeight+1,c.querySelector('.body').scrollHeight<=c.clientHeight].join('|')})()");
            Check(one == "\"Update The Informant from Dependabot|Checks passed|true|true\"", "one pull request in the headline: " + one);
            await v.TestScript("src.jobs=window.__jobs");
            // Nothing in the card is cut off: the widest heading font, at the sizes the card comes in, with one or several Claude accounts.
            await v.TestScript("""
                (()=>{const n=Date.now()/1000,u=(w,f)=>({at:n,five_hour:f,five_hour_resets_at:n+9000,seven_day:w,seven_day_resets_at:n+260000});window.__ns=src.nightstate;
                window.__acc=(k)=>{src.nightstate={data:{usage:u(.71,.1),accounts:k?[{name:'Secondary',enabled:true,usage:u(0,.01)},{name:'Main',main:true,enabled:true,usage:u(.71,.1)}]:[]}}};
                src.prs.data.list[0].title='Update uv-build requirement from <0.14.0,>=0.13.9 to >=0.14.0,<0.15.0 in the python-dependencies group across 1 directory';
                draw()})()
                """);
            var theme = ConfigService.Current.Theme;
            var headingWas = theme.HeadingFont;
            theme.HeadingFont = "Michroma";
            ThemeService.Apply(theme);
            await Task.Delay(1500);
            Check(await v.TestScript("[...document.fonts].some(f=>/Michroma/.test(f.family)&&f.status==='loaded')") == "true", "the wide heading font is in use");
            var cutOff = await v.TestScript("""
                (()=>{const c=cards.focus,bad=[];for(const k of [0,1])for(const [w,h] of [[760,210],[637,288],[520,230],[900,250],[480,300],[380,320]]){__acc(k);c.style.cssText=`width:${w}px;height:${h}px;min-height:0`;c.__key='';render('focus');
                const r=c.getBoundingClientRect(),t=c.querySelector('.fh'),p=c.querySelector('.prt'),out=[...c.querySelectorAll('.body *')].filter(e=>{const x=e.getBoundingClientRect();return x.height&&(x.bottom>r.bottom+1||x.top<r.top-1||x.right>r.right+1)}).length;
                if(out||t.scrollHeight>t.clientHeight+2||p.scrollHeight>p.clientHeight+2)bad.push([k,w,h,out,c.className].join(' '))}return bad.join('; ')})()
                """);
            Check(cutOff == "\"\"", "nothing in Needs you is cut off, at any size: " + cutOff);
            foreach (var (k, wide, high) in new[] { (0, 760, 210), (1, 760, 210), (1, 480, 300) })
            {
                await v.TestScript($"__acc({k});cards.focus.style.cssText='width:{wide}px;height:{high}px;min-height:0';cards.focus.__key='';render('focus')");
                await Task.Delay(300);
                await v.TestPicture(Path.Combine(dir, $"Fit-{k}-{wide}.png"));
            }
            await v.TestScript("cards.focus.style.cssText='';src.nightstate=window.__ns;draw()");
            theme.HeadingFont = headingWas;
            ThemeService.Apply(theme);
            await Task.Delay(500);
            CaptureScreen(w, Path.Combine(dir, "Dash-pr.png"));
            await v.TestScript("src.prs=__prs;loc.modules=__mods;draw()");
            w.Navigate("Today");
            await Task.Delay(1500);
            Check(await v.TestScript("cards.needs.textContent.includes('Update Orpheus from a-friendMake <b>the sidebar</b> narrowerChecks failed')&&!cards.needs.querySelector('.need b b')") == "true", "Today's Needs you shows them as text");
            CaptureScreen(w, Path.Combine(dir, "Today-prs.png"));
            w.Navigate("Dashboard");
            await Task.Delay(800);
            await v.TestScript("src.prs={data:{state:'nogh',repos:0,list:[]}};place();draw()");
            Check(await v.TestScript("cards.prs.hidden") == "true", "without gh it isn't on the dashboard");
            await v.TestScript("showPulls()");
            await Task.Delay(800);
            Check(DashPanels.Get("prs", "show") == "1" && await v.TestScript("!cards.prs.hidden&&cards.prs.textContent.includes('GitHub command line (gh) isn’t installed')") == "true", "asked for, it says what's missing");
            DashPanels.Set("prs", "show", "");
            v.Reload();
            SamplePullRequests();
            await Task.Delay(800);
        }
        finally { PullRequests.Browser = was; }
    }
}
#endif
