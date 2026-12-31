using System.Collections.Generic;
using System.Linq;
using Verse;

namespace WaylithMinds.Narrative;

public class MindMemory : IExposable
{
    public int tick;
    public int seq;
    public string kind;
    public string text;
    public int importance;
    public int other = -1;
    public float amount;
    public string from;
    public int by = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref seq, "seq");
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref text, "text");
        Scribe_Values.Look(ref importance, "importance");
        Scribe_Values.Look(ref other, "other", -1);
        Scribe_Values.Look(ref amount, "amount");
        Scribe_Values.Look(ref from, "from");
        Scribe_Values.Look(ref by, "by", -1);
    }
}

public class MindCaptive : IExposable
{
    public int tick = -1;
    public float defiance;
    public float resist = 1f;
    public float escape = 1f;
    public float convert = 1f;
    public string stance;
    public string reason;
    public int seenSeq;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick", -1);
        Scribe_Values.Look(ref defiance, "defiance");
        Scribe_Values.Look(ref resist, "resist", 1f);
        Scribe_Values.Look(ref escape, "escape", 1f);
        Scribe_Values.Look(ref convert, "convert", 1f);
        Scribe_Values.Look(ref stance, "stance");
        Scribe_Values.Look(ref reason, "reason");
        Scribe_Values.Look(ref seenSeq, "seenSeq");
    }
}

public class MindBelief : IExposable
{
    public int other = -1;
    public string name;
    public string word;
    public float confidence;
    public int tick;
    public int eventTick = -1;
    public string source;

    public void ExposeData()
    {
        Scribe_Values.Look(ref other, "other", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref word, "word");
        Scribe_Values.Look(ref confidence, "confidence");
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref eventTick, "eventTick", -1);
        Scribe_Values.Look(ref source, "source");
    }
}

public class MindGoal : IExposable
{
    public string kind;
    public string target;
    public float weight;
    public int expires;
    public bool fulfilled;
    public string source;
    public string origin;
    public int targetId = -1;

    internal bool Active(int now)
    {
        return now < expires;
    }

    internal string KindLabel => ("Minds_GoalKind_" + kind).TryTranslate(out TaggedString label) ? label.Resolve() : kind;

    internal string TargetLabel
    {
        get
        {
            WorkTypeDef work = kind == "work" ? DefDatabase<WorkTypeDef>.GetNamedSilentFail(target) : null;
            return work == null ? target : new[] { work.gerundLabel, work.labelShort, work.label }.FirstOrDefault(n => !n.NullOrEmpty()) ?? target;
        }
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref target, "target");
        Scribe_Values.Look(ref weight, "weight");
        Scribe_Values.Look(ref expires, "expires");
        Scribe_Values.Look(ref fulfilled, "fulfilled");
        Scribe_Values.Look(ref source, "source");
        Scribe_Values.Look(ref origin, "origin");
        Scribe_Values.Look(ref targetId, "targetId", -1);
    }
}

public class MindGrievance : IExposable
{
    internal const string Open = "open";
    internal const string Settled = "settled";
    internal const string Lapsed = "lapsed";

    public int raised;
    public int deadline;
    public string cause;
    public string reason;
    public int answers;
    public List<string> answeredBy = new();
    public string state = Open;
    public int closed = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref raised, "raised");
        Scribe_Values.Look(ref deadline, "deadline");
        Scribe_Values.Look(ref cause, "cause");
        Scribe_Values.Look(ref reason, "reason");
        Scribe_Values.Look(ref answers, "answers");
        Scribe_Collections.Look(ref answeredBy, "answeredBy", LookMode.Value);
        Scribe_Values.Look(ref state, "state", Open);
        Scribe_Values.Look(ref closed, "closed", -1);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            answeredBy ??= new List<string>();
        }
    }
}

public class MindProposal : IExposable
{
    internal const string Whim = "whim";
    internal const string Goal = "goal";

    public string what;
    public string kind;
    public string target;
    public int targetId = -1;
    public float score;
    public string reason;

    public void ExposeData()
    {
        Scribe_Values.Look(ref what, "what");
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref target, "target");
        Scribe_Values.Look(ref targetId, "targetId", -1);
        Scribe_Values.Look(ref score, "score");
        Scribe_Values.Look(ref reason, "reason");
    }
}

public class MindOpinion : IExposable
{
    public int tick;
    public int other = -1;
    public string name;
    public int delta;
    public string reason;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref other, "other", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref delta, "delta");
        Scribe_Values.Look(ref reason, "reason");
    }
}

public class MindTask : IExposable
{
    public string kind;
    public string work;
    public string target;
    public int from = -1;
    public string fromName;
    public string reason;
    public int created;
    public int until;
    public bool done;
    public int set = -1;
    public int restore = -1;
    public List<string> hours = new();

    internal bool Open(int now)
    {
        return now < until;
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref work, "work");
        Scribe_Values.Look(ref target, "target");
        Scribe_Values.Look(ref from, "from", -1);
        Scribe_Values.Look(ref fromName, "fromName");
        Scribe_Values.Look(ref reason, "reason");
        Scribe_Values.Look(ref created, "created");
        Scribe_Values.Look(ref until, "until");
        Scribe_Values.Look(ref done, "done");
        Scribe_Values.Look(ref set, "set", -1);
        Scribe_Values.Look(ref restore, "restore", -1);
        Scribe_Collections.Look(ref hours, "hours", LookMode.Value);
        hours ??= new List<string>();
    }
}

public class MindDecision : IExposable
{
    public int tick;
    public string kind;
    public string text;
    public string reason;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref text, "text");
        Scribe_Values.Look(ref reason, "reason");
    }
}

public class MindConcern : IExposable
{
    public string kind;
    public float utility;
    public float threshold;
    public string reason;
    public string authority;

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref utility, "utility");
        Scribe_Values.Look(ref threshold, "threshold");
        Scribe_Values.Look(ref reason, "reason");
        Scribe_Values.Look(ref authority, "authority");
    }
}

public class MindAsk : IExposable
{
    public string kind;
    public int to = -1;
    public int tick;
    public bool accepted;
    public bool delivered;

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref to, "to", -1);
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref accepted, "accepted");
        Scribe_Values.Look(ref delivered, "delivered");
    }
}

public class PawnMind : IExposable
{
    internal const int OpinionCap = 12;

    public int pawnId = -1;
    public string name;
    public int createdTick;
    public List<MindMemory> memories = new();
    public int nextSeq = 1;
    public int reflectedSeq;
    public int reflectionTick = -1;
    public string reflectionText;
    public string moodNote;
    public List<float> bias = new();
    public List<MindGoal> goals = new();
    public List<MindOpinion> opinions = new();
    public List<MindBelief> beliefs = new();
    public string wish;
    public string wishSource;
    public string biography;
    public int lastAttemptTick = -1;
    public string status;
    public string pendingEvent;
    public WhimScheduler whims = new();
    public MindPreferences preferences = new();
    public MindSocial social = new();
    public List<MindTask> tasks = new();
    public List<MindDecision> decisions = new();
    public List<MindConcern> concerns = new();
    public List<MindAsk> asks = new();
    public int concernTick = -1;
    public int nextDeliberation = -1;
    public int lastDeliberation = -1;
    internal int escortJob = -1;
    internal int escortedHunt = -1;
    public bool workAssessed;
    public bool workDefaults;
    public bool baselineTaken;
    public int siestaStart = -1;
    public int idleSince = -1;
    public int busySince = -1;
    public Dictionary<string, int> ownedWork = new();
    public Dictionary<string, int> workBaseline = new();
    public Dictionary<string, int> workOriginal = new();
    public List<string> ownedHours = new();
    public List<string> hourBaseline = new();
    public Dictionary<string, int> backoffUntil = new();
    public Dictionary<string, int> backoffCount = new();
    public List<MindAmbition> ambitions = new();
    public int ambitionTick = -1;
    public MindValues values = new();
    public List<MindShift> shifts = new();
    public List<float> drift = new();
    public string driftAxes;
    public int driftSeq;
    public List<MindProposal> proposals = new();
    public MindGrievance grievance;
    public int arrived = -1;
    public int seen = -1;
    public int thought = -1;
    public int visits;
    public List<MindBelief> regard = new();
    public MindCaptive captive;

    internal int NewSinceReflection
    {
        get
        {
            int count = 0;
            for (int i = memories.Count - 1; i >= 0 && memories[i].seq > reflectedSeq; i--)
            {
                count++;
            }
            return count;
        }
    }

    internal int LastSeq => nextSeq - 1;

    internal MindMemory Add(int tick, string kind, string text, int importance, int other)
    {
        var memory = new MindMemory { tick = tick, seq = nextSeq++, kind = kind, text = text, importance = importance, other = other };
        memories.Add(memory);
        int cap = NarrativeConfig.Current.MemoryCap;
        while (memories.Count > cap)
        {
            int drop = 0;
            for (int i = 1; i < memories.Count; i++)
            {
                if (memories[i].importance < memories[drop].importance)
                {
                    drop = i;
                }
            }
            memories.RemoveAt(drop);
        }
        return memory;
    }

    internal void Fold(int count, int maxChars)
    {
        if (count <= 0 || count >= memories.Count)
        {
            return;
        }
        string line = string.Join("; ", memories.Take(count).Select(m => m.text.Trim().TrimEnd('.')));
        biography = biography.NullOrEmpty() ? line : biography + "; " + line;
        if (biography.Length > maxChars)
        {
            biography = "..." + biography.Substring(biography.Length - maxChars);
        }
        memories.RemoveRange(0, count);
    }

    internal MindMemory Recent(string kind, int other, int since)
    {
        for (int i = memories.Count - 1; i >= 0 && memories[i].tick >= since; i--)
        {
            MindMemory memory = memories[i];
            if (memory.kind == kind && memory.other == other && memory.seq > reflectedSeq)
            {
                return memory;
            }
        }
        return null;
    }

    internal bool Repeats(string kind, string text, int since)
    {
        for (int i = memories.Count - 1; i >= 0 && memories[i].tick >= since; i--)
        {
            if (memories[i].kind == kind && memories[i].text == text)
            {
                return true;
            }
        }
        return false;
    }

    internal float[] Bias(int axes)
    {
        while (bias.Count < axes)
        {
            bias.Add(0f);
        }
        return bias.Take(axes).ToArray();
    }

    internal void AddOpinion(MindOpinion opinion)
    {
        opinions.Add(opinion);
        if (opinions.Count > OpinionCap)
        {
            opinions.RemoveRange(0, opinions.Count - OpinionCap);
        }
    }

    internal void AddDecision(MindDecision decision, int cap)
    {
        decisions.Add(decision);
        if (decisions.Count > cap)
        {
            decisions.RemoveRange(0, decisions.Count - cap);
        }
    }

    internal void AddAsk(MindAsk ask, int cap)
    {
        asks.Add(ask);
        if (asks.Count > cap)
        {
            asks.RemoveRange(0, asks.Count - cap);
        }
    }

    internal MindBelief Belief(int other, string word)
    {
        return beliefs.FirstOrDefault(b => b.other == other && b.word == word);
    }

    internal void TrimBeliefs(int cap)
    {
        while (beliefs.Count > cap)
        {
            beliefs.Remove(beliefs.OrderBy(b => b.confidence).ThenBy(b => b.tick).First());
        }
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref createdTick, "createdTick");
        Scribe_Collections.Look(ref memories, "memories", LookMode.Deep);
        Scribe_Values.Look(ref nextSeq, "nextSeq", 1);
        Scribe_Values.Look(ref reflectedSeq, "reflectedSeq");
        Scribe_Values.Look(ref reflectionTick, "reflectionTick", -1);
        Scribe_Values.Look(ref reflectionText, "reflectionText");
        Scribe_Values.Look(ref moodNote, "moodNote");
        Scribe_Collections.Look(ref bias, "bias", LookMode.Value);
        Scribe_Collections.Look(ref goals, "goals", LookMode.Deep);
        Scribe_Collections.Look(ref opinions, "opinions", LookMode.Deep);
        Scribe_Collections.Look(ref beliefs, "beliefs", LookMode.Deep);
        Scribe_Values.Look(ref wish, "wish");
        Scribe_Values.Look(ref wishSource, "wishSource");
        Scribe_Values.Look(ref biography, "biography");
        Scribe_Values.Look(ref lastAttemptTick, "lastAttemptTick", -1);
        Scribe_Values.Look(ref status, "status");
        Scribe_Values.Look(ref pendingEvent, "pendingEvent");
        Scribe_Deep.Look(ref whims, "whims");
        Scribe_Deep.Look(ref preferences, "preferences");
        Scribe_Deep.Look(ref social, "social");
        Scribe_Collections.Look(ref tasks, "tasks", LookMode.Deep);
        Scribe_Collections.Look(ref decisions, "decisions", LookMode.Deep);
        Scribe_Collections.Look(ref concerns, "concerns", LookMode.Deep);
        Scribe_Collections.Look(ref asks, "asks", LookMode.Deep);
        Scribe_Values.Look(ref concernTick, "concernTick", -1);
        Scribe_Values.Look(ref nextDeliberation, "nextDeliberation", -1);
        Scribe_Values.Look(ref lastDeliberation, "lastDeliberation", -1);
        Scribe_Values.Look(ref escortJob, "escortJob", -1);
        Scribe_Values.Look(ref escortedHunt, "escortedHunt", -1);
        Scribe_Values.Look(ref workAssessed, "workAssessed");
        Scribe_Values.Look(ref workDefaults, "workDefaults");
        Scribe_Values.Look(ref baselineTaken, "baselineTaken");
        Scribe_Values.Look(ref siestaStart, "siestaStart", -1);
        Scribe_Values.Look(ref idleSince, "idleSince", -1);
        Scribe_Values.Look(ref busySince, "busySince", -1);
        Scribe_Collections.Look(ref ownedWork, "ownedWork", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref workBaseline, "workBaseline", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref workOriginal, "workOriginal", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref ownedHours, "ownedHours", LookMode.Value);
        Scribe_Collections.Look(ref hourBaseline, "hourBaseline", LookMode.Value);
        Scribe_Collections.Look(ref backoffUntil, "backoffUntil", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref backoffCount, "backoffCount", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref ambitions, "ambitions", LookMode.Deep);
        Scribe_Values.Look(ref ambitionTick, "ambitionTick", -1);
        Scribe_Deep.Look(ref values, "values");
        Scribe_Collections.Look(ref shifts, "shifts", LookMode.Deep);
        Scribe_Collections.Look(ref drift, "drift", LookMode.Value);
        Scribe_Values.Look(ref driftAxes, "driftAxes");
        Scribe_Values.Look(ref driftSeq, "driftSeq");
        Scribe_Collections.Look(ref proposals, "proposals", LookMode.Deep);
        Scribe_Deep.Look(ref grievance, "grievance");
        Scribe_Values.Look(ref arrived, "arrived", -1);
        Scribe_Values.Look(ref seen, "seen", -1);
        Scribe_Values.Look(ref thought, "thought", -1);
        Scribe_Values.Look(ref visits, "visits");
        Scribe_Collections.Look(ref regard, "regard", LookMode.Deep);
        Scribe_Deep.Look(ref captive, "captive");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            regard ??= new List<MindBelief>();
            regard.RemoveAll(b => b == null);
            drift ??= new List<float>();
            proposals ??= new List<MindProposal>();
            proposals.RemoveAll(p => p == null);
            values ??= new MindValues();
            shifts ??= new List<MindShift>();
            shifts.RemoveAll(s => s == null);
            ambitions ??= new List<MindAmbition>();
            ambitions.RemoveAll(a => a == null || a.family.NullOrEmpty());
            tasks ??= new List<MindTask>();
            tasks.RemoveAll(t => t == null);
            decisions ??= new List<MindDecision>();
            decisions.RemoveAll(d => d == null);
            concerns ??= new List<MindConcern>();
            concerns.RemoveAll(c => c == null);
            asks ??= new List<MindAsk>();
            asks.RemoveAll(a => a == null);
            ownedWork ??= new Dictionary<string, int>();
            workBaseline ??= new Dictionary<string, int>();
            workOriginal ??= new Dictionary<string, int>();
            foreach (string work in workOriginal.Where(p => p.Value is < 0 or > 4 || DefDatabase<WorkTypeDef>.GetNamedSilentFail(p.Key) == null).Select(p => p.Key).ToList())
            {
                Log.Error($"{MindsMod.Tag} pawn mind section workOriginal rejected {work}={workOriginal[work]} on load and dropped it");
                workOriginal.Remove(work);
            }
            ownedHours ??= new List<string>();
            hourBaseline ??= new List<string>();
            backoffUntil ??= new Dictionary<string, int>();
            backoffCount ??= new Dictionary<string, int>();
            memories ??= new List<MindMemory>();
            bias ??= new List<float>();
            goals ??= new List<MindGoal>();
            opinions ??= new List<MindOpinion>();
            beliefs ??= new List<MindBelief>();
            beliefs.RemoveAll(b => b == null);
            whims ??= new WhimScheduler();
            preferences ??= new MindPreferences();
            social ??= new MindSocial();
        }
    }
}
