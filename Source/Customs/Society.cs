using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Customs;

public class CustomStance : IExposable
{
    public int pawn = -1;
    public string name;
    public bool forIt;
    public float score;
    public string reason;

    public void ExposeData()
    {
        Scribe_Values.Look(ref pawn, "pawn", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref forIt, "forIt");
        Scribe_Values.Look(ref score, "score");
        Scribe_Values.Look(ref reason, "reason");
    }
}

public class Custom : IExposable
{
    internal const string Adopted = "adopted";
    internal const string Lapsed = "lapsed";
    internal const string Forgotten = "forgotten";
    internal const string Weakened = "weakened";
    internal const string Dropped = "dropped";
    internal const int TeachingHistoryLimit = 16;

    public int id;
    public string template;
    public Dictionary<string, float> parameters = new();
    public float strength;
    public string state = Adopted;
    public int adopted = -1;
    public int ended = -1;
    public string lapse;
    public string origin;
    public string originText;
    public int originTick = -1;
    public string originReason;
    public string originDecision;
    public int proposer = -1;
    public string proposerName;
    public string decidedBy;
    public List<CustomStance> stances = new();
    public List<CustomTeaching> teachings = new();
    public int omittedTeachings;
    public int bound;
    public int lastBound = -1;
    public int kept;
    public int breaches;
    public int lastBreach = -1;
    public int costs;
    public int lastCost = -1;
    public int lastJudged = -1;
    public int unanswered;
    public int proofs;

    internal bool Active => state == Adopted;

    internal void RecordTeaching(Holding holding, string learner)
    {
        teachings.Add(new CustomTeaching
        {
            learner = holding.pawn, learnerName = learner, teacher = holding.teacher,
            teacherName = holding.teacherName, tick = holding.learnedAt,
        });
        if (teachings.Count > TeachingHistoryLimit)
        {
            teachings.RemoveAt(1);
            omittedTeachings++;
        }
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref template, "template");
        Scribe_Collections.Look(ref parameters, "parameters", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref strength, "strength");
        Scribe_Values.Look(ref state, "state", Adopted);
        Scribe_Values.Look(ref adopted, "adopted", -1);
        Scribe_Values.Look(ref ended, "ended", -1);
        Scribe_Values.Look(ref lapse, "lapse");
        Scribe_Values.Look(ref origin, "origin");
        Scribe_Values.Look(ref originText, "originText");
        Scribe_Values.Look(ref originTick, "originTick", -1);
        Scribe_Values.Look(ref originReason, "originReason");
        Scribe_Values.Look(ref originDecision, "originDecision");
        Scribe_Values.Look(ref proposer, "proposer", -1);
        Scribe_Values.Look(ref proposerName, "proposerName");
        Scribe_Values.Look(ref decidedBy, "decidedBy");
        Scribe_Collections.Look(ref stances, "stances", LookMode.Deep);
        Scribe_Collections.Look(ref teachings, "teachings", LookMode.Deep);
        Scribe_Values.Look(ref omittedTeachings, "omittedTeachings");
        Scribe_Values.Look(ref bound, "bound");
        Scribe_Values.Look(ref lastBound, "lastBound", -1);
        Scribe_Values.Look(ref kept, "kept");
        Scribe_Values.Look(ref breaches, "breaches");
        Scribe_Values.Look(ref lastBreach, "lastBreach", -1);
        Scribe_Values.Look(ref costs, "costs");
        Scribe_Values.Look(ref lastCost, "lastCost", -1);
        Scribe_Values.Look(ref lastJudged, "lastJudged", -1);
        Scribe_Values.Look(ref unanswered, "unanswered");
        Scribe_Values.Look(ref proofs, "proofs");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            parameters ??= new Dictionary<string, float>();
            stances ??= new List<CustomStance>();
            stances.RemoveAll(s => s == null);
            teachings?.RemoveAll(t => t == null);
        }
    }
}

public class CustomTeaching : IExposable
{
    public int learner = -1;
    public string learnerName;
    public int teacher = -1;
    public string teacherName;
    public int tick = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref learner, "learner", -1);
        Scribe_Values.Look(ref learnerName, "learnerName");
        Scribe_Values.Look(ref teacher, "teacher", -1);
        Scribe_Values.Look(ref teacherName, "teacherName");
        Scribe_Values.Look(ref tick, "tick", -1);
    }
}

public class Answer : IExposable
{
    public int breaker = -1;
    public int home = -1;
    public string name;
    public int custom = -1;
    public int tick;
    public int deadline;
    public float severity;
    public string what;
    public int hunt = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref breaker, "breaker", -1);
        Scribe_Values.Look(ref home, "home", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref custom, "custom", -1);
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref deadline, "deadline");
        Scribe_Values.Look(ref severity, "severity");
        Scribe_Values.Look(ref what, "what");
        Scribe_Values.Look(ref hunt, "hunt", -1);
    }
}

public class Proposal : IExposable
{
    internal const string Adopt = "adopt";
    internal const string Tighten = "tighten";
    internal const string Loosen = "loosen";
    internal const string Drop = "drop";
    internal const string Upbringing = "upbringing";
    internal const string Pending = "pending";
    internal const string Heard = "heard";
    internal const string Carried = "carried";
    internal const string Amended = "amended";
    internal const string Rejected = "rejected";

    public int id;
    public string kind;
    public string template;
    public Dictionary<string, float> parameters = new();
    public int custom = -1;
    public string origin;
    public string originText;
    public int originTick = -1;
    public int proposer = -1;
    public int home = -1;
    public string proposerName;
    public string reason;
    public int tick;
    public string state = Pending;
    public int decided = -1;
    public string decidedBy;
    public string verdict;
    public List<CustomStance> stances = new();

    internal bool Open => state is Pending or Heard;

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref template, "template");
        Scribe_Collections.Look(ref parameters, "parameters", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref custom, "custom", -1);
        Scribe_Values.Look(ref origin, "origin");
        Scribe_Values.Look(ref originText, "originText");
        Scribe_Values.Look(ref originTick, "originTick", -1);
        Scribe_Values.Look(ref proposer, "proposer", -1);
        Scribe_Values.Look(ref home, "home", -1);
        Scribe_Values.Look(ref proposerName, "proposerName");
        Scribe_Values.Look(ref reason, "reason");
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref state, "state", Pending);
        Scribe_Values.Look(ref decided, "decided", -1);
        Scribe_Values.Look(ref decidedBy, "decidedBy");
        Scribe_Values.Look(ref verdict, "verdict");
        Scribe_Collections.Look(ref stances, "stances", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            parameters ??= new Dictionary<string, float>();
            stances ??= new List<CustomStance>();
            stances.RemoveAll(s => s == null);
        }
    }
}

public class Holding : IExposable
{
    public int pawn = -1;
    public int custom = -1;
    public float hold;
    public string stance;
    public int teacher = -1;
    public string teacherName;
    public int learnedAt = -1;
    public bool overruled;
    public int since = -1;
    public int lastBreach = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref lastBreach, "lastBreach", -1);
        Scribe_Values.Look(ref pawn, "pawn", -1);
        Scribe_Values.Look(ref custom, "custom", -1);
        Scribe_Values.Look(ref hold, "hold");
        Scribe_Values.Look(ref stance, "stance");
        Scribe_Values.Look(ref teacher, "teacher", -1);
        Scribe_Values.Look(ref teacherName, "teacherName");
        Scribe_Values.Look(ref learnedAt, "learnedAt", -1);
        Scribe_Values.Look(ref overruled, "overruled");
        Scribe_Values.Look(ref since, "since", -1);
    }
}

public class GraveRecord : IExposable
{
    public int tick;
    public int home = -1;
    public string kind;
    public string text;
    public int victim = -1;
    public int cause = -1;
    public int proposal = -1;
    public string outcome;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref home, "home", -1);
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref text, "text");
        Scribe_Values.Look(ref victim, "victim", -1);
        Scribe_Values.Look(ref cause, "cause", -1);
        Scribe_Values.Look(ref proposal, "proposal", -1);
        Scribe_Values.Look(ref outcome, "outcome");
    }
}

public class Society : IExposable
{
    public string faction;
    public int nextId = 1;
    public int nextProposal = 1;
    public List<Custom> customs = new();
    public List<Proposal> proposals = new();
    public List<GraveRecord> events = new();
    public Dictionary<string, int> lastProposed = new();
    public List<Holding> holdings = new();
    public List<Answer> answers = new();
    public Dictionary<int, int> members = new();
    internal int legacyHungerSince = -1;
    public int mootProposal = -1;
    public string mootKind;
    public int mootLord = -1;
    public int mootStart = -1;
    public int mootDeadline = -1;
    public List<int> mootAttendees = new();

    internal Holding HoldingOf(int pawn, int custom) => holdings.FirstOrDefault(h => h.pawn == pawn && h.custom == custom);
    private CurfewEpisode legacyCurfew;
    private int legacyCurfewSince = -1;
    public List<int> watchers = new();
    internal int displacedWatchCustom = -1;
    internal HashSet<int> displacedWatchers = new();

    internal void SetWatchPractice(int id)
    {
        if (displacedWatchCustom == id) return;
        displacedWatchCustom = id;
        displacedWatchers.Clear();
    }

    internal IEnumerable<Custom> Active => customs.Where(c => c.Active);

    internal Custom Holding(string template) => customs.FirstOrDefault(c => c.Active && c.template == template);

    internal Faction Faction => Find.FactionManager?.AllFactionsListForReading.FirstOrDefault(f => f.GetUniqueLoadID() == faction);

    public void ExposeData()
    {
        Scribe_Values.Look(ref faction, "faction");
        Scribe_Values.Look(ref nextId, "nextId", 1);
        Scribe_Values.Look(ref nextProposal, "nextProposal", 1);
        Scribe_Collections.Look(ref customs, "customs", LookMode.Deep);
        Scribe_Collections.Look(ref proposals, "proposals", LookMode.Deep);
        Scribe_Collections.Look(ref events, "events", LookMode.Deep);
        Scribe_Collections.Look(ref lastProposed, "lastProposed", LookMode.Value, LookMode.Value);
        if (Scribe.mode == LoadSaveMode.LoadingVars) Scribe_Values.Look(ref legacyHungerSince, "hungerSince", -1);
        Scribe_Collections.Look(ref holdings, "holdings", LookMode.Deep);
        Scribe_Collections.Look(ref answers, "answers", LookMode.Deep);
        Scribe_Collections.Look(ref members, "members", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref mootProposal, "mootProposal", -1);
        Scribe_Values.Look(ref mootKind, "mootKind");
        Scribe_Values.Look(ref mootLord, "mootLord", -1);
        Scribe_Values.Look(ref mootStart, "mootStart", -1);
        Scribe_Values.Look(ref mootDeadline, "mootDeadline", -1);
        Scribe_Collections.Look(ref mootAttendees, "mootAttendees", LookMode.Value);
        if (Scribe.mode != LoadSaveMode.Saving)
        {
            (legacyCurfew ??= new CurfewEpisode()).ExposeData();
            Scribe_Values.Look(ref legacyCurfewSince, "curfewSince", -1);
        }
        Scribe_Collections.Look(ref watchers, "watchers", LookMode.Value);
        Scribe_Values.Look(ref displacedWatchCustom, "displacedWatchCustom", -1);
        Scribe_Collections.Look(ref displacedWatchers, "displacedWatchers", LookMode.Value);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            customs ??= new List<Custom>();
            customs.RemoveAll(c => c == null || c.template.NullOrEmpty());
            proposals ??= new List<Proposal>();
            proposals.RemoveAll(p => p == null || p.template.NullOrEmpty());
            events ??= new List<GraveRecord>();
            events.RemoveAll(e => e == null);
            lastProposed ??= new Dictionary<string, int>();
            holdings ??= new List<Holding>();
            holdings.RemoveAll(h => h == null);
            answers ??= new List<Answer>();
            members ??= new Dictionary<int, int>();
            answers.RemoveAll(a => a == null);
            mootAttendees ??= new List<int>();
            watchers ??= new List<int>();
            displacedWatchers ??= new HashSet<int>();
        }
    }

    internal CurfewEpisode TakeLegacyCurfew()
    {
        CurfewEpisode episode = legacyCurfew;
        legacyCurfew = null;
        if (episode == null || legacyCurfewSince < 0 && episode.restricted.Count == 0)
        {
            return null;
        }
        if (legacyCurfewSince < 0) episode.lastThreat = -1;
        return episode;
    }
}

public class HuntRecord : IExposable
{
    public int job = -1;
    public int tick;
    public int end = -1;
    public int hunter = -1;
    public int home = -1;
    public string name;
    public int prey = -1;
    public string preyDef;
    internal Pawn livePrey;
    public float power;
    public float range;
    public int party = 1;
    public int custom = -1;
    public bool harmed;
    public bool heard;
    public bool breach;
    public string outcome;
    public List<int> escorts = new();

    public void ExposeData()
    {
        Scribe_Values.Look(ref job, "job", -1);
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref end, "end", -1);
        Scribe_Values.Look(ref hunter, "hunter", -1);
        Scribe_Values.Look(ref home, "home", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref prey, "prey", -1);
        Scribe_Values.Look(ref preyDef, "preyDef");
        if (end < 0)
        {
            Scribe_References.Look(ref livePrey, "livePrey");
        }
        Scribe_Values.Look(ref power, "power");
        Scribe_Values.Look(ref range, "range");
        Scribe_Values.Look(ref party, "party", 1);
        Scribe_Values.Look(ref custom, "custom", -1);
        Scribe_Values.Look(ref harmed, "harmed");
        Scribe_Values.Look(ref heard, "heard");
        Scribe_Values.Look(ref breach, "breach");
        Scribe_Values.Look(ref outcome, "outcome");
        Scribe_Collections.Look(ref escorts, "escorts", LookMode.Value);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            escorts ??= new List<int>();
        }
    }
}

public class BindingRecord : IExposable
{
    public int tick;
    public string template;
    public string point;
    public int pawn = -1;
    public string name;
    public string verdict;
    public string text;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref template, "template");
        Scribe_Values.Look(ref point, "point");
        Scribe_Values.Look(ref pawn, "pawn", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref verdict, "verdict");
        Scribe_Values.Look(ref text, "text");
    }
}
