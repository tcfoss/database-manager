using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgExclusionNormalizer(INormalizeComponents componentNormalizer, INormalizeSql sqlNormalizer)
{
    private readonly INormalizeComponents _componentNormalizer = componentNormalizer;
    private readonly PgIndexNormalizer _indexNormalizer = new(componentNormalizer, sqlNormalizer);

    public PgTableConstraint.Exclusion Normalize(StatementTableConstraint.PgExclusion exclusion, Identifier name,
        IndexMethod method, Identifier? tablespace, SourceRef? sourceRef)
    {
        if (exclusion.Elements.Count == 0)
        {
            throw new SqlSyntaxException.EmptyIndexColumnList("An EXCLUDE constraint", sourceRef);
        }

        SqlValueList<PgTableConstraint.Exclusion.Element> elements = exclusion.Elements.Map(element => new PgTableConstraint.Exclusion.Element(
            _indexNormalizer.NormalizeKeyPart(element.Key, method, sourceRef),
            element.Operator with
            {
                Schema = _componentNormalizer.NormalizeSingleIdentifierNullable(element.Operator.Schema),
                UseOperatorSyntax = element.Operator.Schema != null
            }));

        (Expression? predicate, Expression? comparablePredicate) = _indexNormalizer.NormalizePredicate(exclusion.Predicate);
        PgBackingIndex storage = PgIndexNormalizer.ApplyStorageParameters(new PgBackingIndex { Tablespace = tablespace },
            exclusion.IndexParameters?.StorageParameters, name, sourceRef, "EXCLUDE index");
        return new PgTableConstraint.Exclusion(elements, name)
        {
            Options = PgConstraintNormalizer.Normalize(exclusion.PgOptions, "EXCLUDE", name, sourceRef, allowDeferrable: true),
            Method = method,
            IncludedColumns = exclusion.IncludedColumns,
            Predicate = predicate,
            NormalizedPredicate = comparablePredicate,
            BackingIndex = PgIndexNormalizer.NormalizeStorage(storage, method, sourceRef, preserveExplicitDefaults: true)
        };
    }
}
