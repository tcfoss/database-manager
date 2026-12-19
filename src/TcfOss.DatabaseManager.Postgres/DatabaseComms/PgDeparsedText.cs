using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

/// <summary>The results of the <see cref="PgDefinitionSql"/> deparse queries.</summary>
public record PgDeparsedText(
    IReadOnlyList<DeparsedColumnEntity> Columns,
    IReadOnlyList<DeparsedRelationEntity> Relations,
    IReadOnlyList<DeparsedDomainEntity> Domains,
    IReadOnlyList<DeparsedObjectEntity> Objects,
    IReadOnlyList<DeparsedPolicyEntity> Policies);
