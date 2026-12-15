namespace TcfOss.DatabaseManager.Postgres.Configuration;

/// <summary>Operator classes, same-type binary operators, and their type information.</summary>
public sealed record PgOperatorClassCatalog(
    IReadOnlyList<PgOperatorClassCatalog.OperatorClass> Classes,
    IReadOnlyList<PgOperatorClassCatalog.CatalogType> Types,
    IReadOnlyList<PgOperatorClassCatalog.BinaryCast> BinaryCasts,
    IReadOnlyList<PgOperatorClassCatalog.BinaryOperator> BinaryOperators)
{
    public readonly record struct SchemaQualifiedName(string Schema, string Name);

    public sealed record OperatorClass(string AccessMethod, SchemaQualifiedName Name, SchemaQualifiedName InputType, bool IsDefault);

    /// <summary>A binary operator with the same left and right operand type.</summary>
    public sealed record BinaryOperator(SchemaQualifiedName Name, SchemaQualifiedName InputType);

    public sealed record CatalogType(SchemaQualifiedName Name, string Kind, string Category, bool IsPreferred,
        SchemaQualifiedName? BaseType = null, SchemaQualifiedName? ArrayType = null, SchemaQualifiedName? ArrayElement = null);

    public readonly record struct BinaryCast(SchemaQualifiedName Source, SchemaQualifiedName Target);

    public static PgOperatorClassCatalog Empty { get; } = new([], [], [], []);
}
