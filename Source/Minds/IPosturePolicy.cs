using Verse;

namespace WaylithMinds.Minds;

internal interface IPosturePolicy
{
    int Decide(float[] obs, Pawn pawn);
}
