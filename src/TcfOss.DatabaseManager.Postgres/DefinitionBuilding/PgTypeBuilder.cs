using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgTypeBuilder(PgConfig config, ComponentNormalizer componentNormalizer, PgTypeResolutionManager typeResolver)
{
    private readonly PgExpressionNormalizer _expressionNormalizer = new(config, componentNormalizer);
    private readonly ComponentNormalizer _componentNormalizer = componentNormalizer;
    private readonly PgTypeResolutionManager _typeResolver = typeResolver;

    public PgCustomType Build(CreateType statement, ObjectIdentifier name, SourceRef source)
    {
        switch (statement)
        {
            case CreateType.Enumerated enumerated:
                if (enumerated.Labels.Distinct(StringComparer.Ordinal).Count() != enumerated.Labels.Count)
                {
                    throw new SqlSyntaxException.SpecifiedMoreThanOnce("enum label", "type", name, source);
                }
                return new PgCustomType.Enumerated(name, [.. enumerated.Labels]);
            case CreateType.Composite composite:
                SqlValueList<PgCompositeTypeField> fields = composite.Attributes.Map(field => new PgCompositeTypeField(
                    _componentNormalizer.NormalizeSingleIdentifier(field.Name),
                    _typeResolver.ResolveStoredType(field.DataType, name, source),
                    _componentNormalizer.NormalizeObjectNameNullable(field.Collation)));
                var fieldNames = new HashSet<string>();
                foreach (PgCompositeTypeField field in fields)
                {
                    if (!fieldNames.Add(field.Name.Name))
                    {
                        throw new SqlSyntaxException.DuplicateColumn(field.Name.Name, name, source);
                    }
                }
                return new PgCustomType.Composite(name, fields);
            case CreateType.PgRange range:
                return new PgCustomType.Range(name, _typeResolver.ResolveStoredType(range.Subtype, name, source))
                {
                    SubtypeOpClass = _componentNormalizer.NormalizeObjectNameNullable(range.SubtypeOpClass),
                    Collation = _componentNormalizer.NormalizeObjectNameNullable(range.Collation),
                    Canonical = range.Canonical == null ? null : new PgTypeSupportFunction(range.Canonical),
                    SubtypeDiff = range.SubtypeDiff == null ? null : new PgTypeSupportFunction(range.SubtypeDiff),
                    MultirangeTypeName = _typeResolver.GetMultirangeName(name).ToObjectName(2)
                };
            case CreateType.PgBase baseType:
                return new PgBaseTypeBuilder(_typeResolver).Build(baseType, name, source);
            case CreateType.PgShell:
                throw new DefinitionException.UnresolvedShellType(name, source);
            default:
                throw new DefensiveGuardException(true, "PostgreSQL type statement", statement.GetType());
        }
    }

    public PgCustomType.Domain BuildDomain(CreateDomain statement, ObjectIdentifier name, SourceRef source)
    {
        SqlValueList<PgDomainConstraint> constraints = statement.Constraints.Map<PgDomainConstraint>(constraint => constraint switch
        {
            StatementDomainConstraint.Nullability nullability => new PgDomainConstraint.Nullability(nullability.NotNull,
                _componentNormalizer.NormalizeSingleIdentifierNullable(nullability.Name)),
            StatementDomainConstraint.Check check => new PgDomainConstraint.Check(
                _expressionNormalizer.NormalizeExpressionNoFlatten(check.Expression),
                _componentNormalizer.NormalizeSingleIdentifier(check.Name
                    ?? throw new DefinitionException.DomainConstraintNameRequired("CHECK constraint", name, source)))
            {
                NormalizedExpression = _expressionNormalizer.NormalizeExpression(check.Expression)
            },
            _ => throw new DefinitionException("PostgreSQL domain constraint " + constraint.GetType().Name, source)
        });
        return new PgCustomType.Domain(name, _typeResolver.ResolveStoredType(statement.DataType, name, source))
        {
            Collation = _componentNormalizer.NormalizeObjectNameNullable(statement.Collation),
            Default = statement.Default == null ? null : _expressionNormalizer.NormalizeExpressionNoFlatten(statement.Default),
            NormalizedDefault = statement.Default == null ? null : _expressionNormalizer.NormalizeExpression(statement.Default),
            Constraints = constraints
        };
    }
}
