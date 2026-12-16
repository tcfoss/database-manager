using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

/// <summary>
/// The routine overloads that can accept a call, and the overload the call binds to when it is known.
/// </summary>
public sealed record RoutineCallSelection(IReadOnlyList<ObjectHandle> Candidates, ObjectHandle? Selected)
{
    /// <summary>
    /// Selects the only candidate when there is exactly one.
    /// </summary>
    public static RoutineCallSelection FromCandidates(IReadOnlyList<ObjectHandle> candidates)
    {
        return new RoutineCallSelection(candidates, candidates.Count == 1 ? candidates[0] : null);
    }
}
