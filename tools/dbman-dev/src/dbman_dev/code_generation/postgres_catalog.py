"""Definition-relevant PostgreSQL catalogs with readable C# names."""

from dbman_dev.code_generation.table_config import ColumnConfig, SchemaJoinConfig, TableConfig


def _class_join(column: str) -> SchemaJoinConfig:
    return SchemaJoinConfig(
        join_clause=(
            f"JOIN pg_catalog.pg_class AS c ON c.oid = t.{column}"
            " JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace"
        ),
        schema_predicate_lhs="n.nspname",
    )


def _namespace_join(column: str) -> SchemaJoinConfig:
    return SchemaJoinConfig(
        join_clause=f"JOIN pg_catalog.pg_namespace AS n ON n.oid = t.{column}",
        schema_predicate_lhs="n.nspname",
    )


def _type_join(column: str) -> SchemaJoinConfig:
    return SchemaJoinConfig(
        join_clause=(
            f"JOIN pg_catalog.pg_type AS p ON p.oid = t.{column}"
            " JOIN pg_catalog.pg_namespace AS n ON n.oid = p.typnamespace"
        ),
        schema_predicate_lhs="n.nspname",
    )


_SCOPED_OBJECTS = """WITH scoped_namespaces AS (
    SELECT oid FROM pg_catalog.pg_namespace WHERE nspname IN ({schemas})
), scoped_objects (class_id, object_id) AS (
    SELECT 'pg_catalog.pg_class'::regclass, oid FROM pg_catalog.pg_class
    WHERE relnamespace IN (SELECT oid FROM scoped_namespaces)
    UNION ALL
    SELECT 'pg_catalog.pg_type'::regclass, oid FROM pg_catalog.pg_type
    WHERE typnamespace IN (SELECT oid FROM scoped_namespaces)
    UNION ALL
    SELECT 'pg_catalog.pg_proc'::regclass, oid FROM pg_catalog.pg_proc
    WHERE pronamespace IN (SELECT oid FROM scoped_namespaces)
    UNION ALL
    SELECT 'pg_catalog.pg_collation'::regclass, oid FROM pg_catalog.pg_collation
    WHERE collnamespace IN (SELECT oid FROM scoped_namespaces)
    UNION ALL
    SELECT 'pg_catalog.pg_constraint'::regclass, oid FROM pg_catalog.pg_constraint
    WHERE connamespace IN (SELECT oid FROM scoped_namespaces)
    UNION ALL
    SELECT 'pg_catalog.pg_extension'::regclass, oid FROM pg_catalog.pg_extension
    WHERE extnamespace IN (SELECT oid FROM scoped_namespaces)
)
"""


_POSTGRES_CONFIGS = {
    "PG_NAMESPACE": TableConfig(
        table_name="pg_namespace",
        schema_name="pg_catalog",
        base_name_override="Schema",
        key_properties=["SchemaId"],
        column_configs=[
            ColumnConfig("oid", "SchemaId"),
            ColumnConfig("nspname", "Name"),
        ],
        data_query_template=(
            "SELECT {columns} FROM {table} WHERE t.nspname IN ('pg_catalog', {schemas}) {order_by}"
        ),
    ),
    "PG_CLASS": TableConfig(
        table_name="pg_class",
        schema_name="pg_catalog",
        base_name_override="Relation",
        key_properties=["RelationId"],
        column_configs=[
            ColumnConfig("oid", "RelationId"),
            ColumnConfig("relname", "Name"),
            ColumnConfig("relnamespace", "SchemaId"),
            ColumnConfig("reltype", "RowTypeId"),
            ColumnConfig("relowner", "OwnerId"),
            ColumnConfig("relam", "AccessMethodId"),
            ColumnConfig("reltablespace", "TablespaceId"),
            ColumnConfig("relpersistence", "Persistence"),
            ColumnConfig("relkind", "RelationKind"),
            ColumnConfig("relrowsecurity", "RowSecurityEnabled"),
            ColumnConfig("relforcerowsecurity", "RowSecurityForced"),
            ColumnConfig("relreplident", "ReplicaIdentity"),
            ColumnConfig("relispartition", "IsPartition"),
            ColumnConfig("relispopulated", "IsPopulated"),
            ColumnConfig("reloptions", "StorageOptions"),
        ],
        schemas_join=_namespace_join("relnamespace"),
    ),
    "PG_ATTRIBUTE": TableConfig(
        table_name="pg_attribute",
        schema_name="pg_catalog",
        base_name_override="Column",
        key_properties=["RelationId", "ColumnNumber"],
        column_configs=[
            ColumnConfig("attrelid", "RelationId"),
            ColumnConfig("attname", "Name"),
            ColumnConfig("atttypid", "DataTypeId"),
            ColumnConfig("attnum", "ColumnNumber"),
            ColumnConfig("atttypmod", "TypeModifier"),
            ColumnConfig(
                "attndims",
                "ArrayDimensions",
                query_template="t.attndims::smallint",
                projected_type="int2",
            ),
            ColumnConfig("attstorage", "StorageMode"),
            ColumnConfig("attcompression", "CompressionMethod"),
            ColumnConfig("attnotnull", "IsNotNull"),
            ColumnConfig("attidentity", "IdentityKind"),
            ColumnConfig("attgenerated", "GenerationKind"),
            ColumnConfig("attislocal", "IsLocal"),
            ColumnConfig(
                "attinhcount",
                "InheritedCount",
                query_template="t.attinhcount::smallint",
                projected_type="int2",
            ),
            ColumnConfig("attcollation", "CollationId"),
        ],
        schemas_join=_class_join("attrelid"),
        additional_predicate="t.attnum > 0 AND NOT t.attisdropped",
    ),
    "PG_TYPE": TableConfig(
        table_name="pg_type",
        schema_name="pg_catalog",
        base_name_override="DataType",
        key_properties=["DataTypeId"],
        column_configs=[
            ColumnConfig("oid", "DataTypeId"),
            ColumnConfig("typname", "Name"),
            ColumnConfig("typnamespace", "SchemaId"),
            ColumnConfig("typowner", "OwnerId"),
            ColumnConfig("typlen", "InternalLength"),
            ColumnConfig("typbyval", "PassedByValue"),
            ColumnConfig("typtype", "TypeKind"),
            ColumnConfig("typcategory", "TypeCategory"),
            ColumnConfig("typispreferred", "IsPreferred"),
            ColumnConfig("typisdefined", "IsDefined"),
            ColumnConfig("typdelim", "ArrayDelimiter"),
            ColumnConfig("typrelid", "CompositeRelationId"),
            ColumnConfig(
                "typsubscript",
                "SubscriptFunctionId",
                query_template="t.typsubscript::oid",
                projected_type="oid",
            ),
            ColumnConfig("typelem", "ElementTypeId"),
            ColumnConfig("typarray", "ArrayTypeId"),
            ColumnConfig(
                "typinput",
                "InputFunctionId",
                query_template="t.typinput::oid",
                projected_type="oid",
            ),
            ColumnConfig(
                "typoutput",
                "OutputFunctionId",
                query_template="t.typoutput::oid",
                projected_type="oid",
            ),
            ColumnConfig(
                "typreceive",
                "ReceiveFunctionId",
                query_template="t.typreceive::oid",
                projected_type="oid",
            ),
            ColumnConfig(
                "typsend", "SendFunctionId", query_template="t.typsend::oid", projected_type="oid"
            ),
            ColumnConfig(
                "typmodin",
                "TypeModifierInputFunctionId",
                query_template="t.typmodin::oid",
                projected_type="oid",
            ),
            ColumnConfig(
                "typmodout",
                "TypeModifierOutputFunctionId",
                query_template="t.typmodout::oid",
                projected_type="oid",
            ),
            ColumnConfig(
                "typanalyze",
                "AnalyzeFunctionId",
                query_template="t.typanalyze::oid",
                projected_type="oid",
            ),
            ColumnConfig("typalign", "Alignment"),
            ColumnConfig("typstorage", "StorageMode"),
            ColumnConfig("typnotnull", "IsNotNull"),
            ColumnConfig("typbasetype", "BaseTypeId"),
            ColumnConfig("typtypmod", "TypeModifier"),
            ColumnConfig("typndims", "ArrayDimensions"),
            ColumnConfig("typcollation", "CollationId"),
            ColumnConfig("typdefault", "DefaultExpression"),
        ],
        data_query_template=(
            "SELECT {columns} FROM {table}"
            " JOIN pg_catalog.pg_namespace AS n ON n.oid = t.typnamespace"
            " WHERE n.nspname IN ('pg_catalog', {schemas}) {order_by}"
        ),
    ),
    "PG_CONSTRAINT": TableConfig(
        table_name="pg_constraint",
        schema_name="pg_catalog",
        base_name_override="Constraint",
        key_properties=["ConstraintId"],
        column_configs=[
            ColumnConfig("oid", "ConstraintId"),
            ColumnConfig("conname", "Name"),
            ColumnConfig("connamespace", "SchemaId"),
            ColumnConfig("contype", "ConstraintKind"),
            ColumnConfig("condeferrable", "IsDeferrable"),
            ColumnConfig("condeferred", "IsInitiallyDeferred"),
            ColumnConfig("convalidated", "IsValidated"),
            ColumnConfig("conrelid", "RelationId"),
            ColumnConfig("contypid", "DataTypeId"),
            ColumnConfig("conindid", "IndexId"),
            ColumnConfig("conparentid", "ParentConstraintId"),
            ColumnConfig("confrelid", "ReferencedRelationId"),
            ColumnConfig("confupdtype", "UpdateAction"),
            ColumnConfig("confdeltype", "DeleteAction"),
            ColumnConfig("confmatchtype", "MatchKind"),
            ColumnConfig("conislocal", "IsLocal"),
            ColumnConfig(
                "coninhcount",
                "InheritedCount",
                query_template="t.coninhcount::smallint",
                projected_type="int2",
            ),
            ColumnConfig("connoinherit", "NoInherit"),
            ColumnConfig("conkey", "ColumnNumbers"),
            ColumnConfig("confkey", "ReferencedColumnNumbers"),
            ColumnConfig("confdelsetcols", "DeleteActionColumnNumbers"),
            ColumnConfig("conexclop", "ExclusionOperatorIds"),
        ],
        schemas_join=_namespace_join("connamespace"),
    ),
    "PG_INDEX": TableConfig(
        table_name="pg_index",
        schema_name="pg_catalog",
        base_name_override="Index",
        key_properties=["IndexId"],
        column_configs=[
            ColumnConfig("indexrelid", "IndexId"),
            ColumnConfig("indrelid", "RelationId"),
            ColumnConfig("indnkeyatts", "KeyColumnCount"),
            ColumnConfig("indisunique", "IsUnique"),
            ColumnConfig("indnullsnotdistinct", "NullsNotDistinct"),
            ColumnConfig("indisprimary", "IsPrimaryKey"),
            ColumnConfig("indisexclusion", "IsExclusionConstraint"),
            ColumnConfig("indisclustered", "IsClustered"),
            ColumnConfig("indisreplident", "IsReplicaIdentity"),
            ColumnConfig("indkey", "ColumnNumbers"),
            ColumnConfig("indcollation", "CollationIds"),
            ColumnConfig("indclass", "OperatorClassIds"),
            ColumnConfig("indoption", "ColumnOptionFlags"),
        ],
        schemas_join=_class_join("indrelid"),
    ),
    "PG_PROC": TableConfig(
        table_name="pg_proc",
        schema_name="pg_catalog",
        base_name_override="Routine",
        key_properties=["RoutineId"],
        column_configs=[
            ColumnConfig("oid", "RoutineId"),
            ColumnConfig("proname", "Name"),
            ColumnConfig("pronamespace", "SchemaId"),
            ColumnConfig("proowner", "OwnerId"),
            ColumnConfig("prolang", "LanguageId"),
            ColumnConfig("procost", "EstimatedCost"),
            ColumnConfig("prorows", "EstimatedRows"),
            ColumnConfig("provariadic", "VariadicTypeId"),
            ColumnConfig(
                "prosupport",
                "SupportFunctionId",
                query_template="t.prosupport::oid",
                projected_type="oid",
            ),
            ColumnConfig("prokind", "RoutineKind"),
            ColumnConfig("prosecdef", "SecurityDefiner"),
            ColumnConfig("proleakproof", "IsLeakproof"),
            ColumnConfig("proisstrict", "IsStrict"),
            ColumnConfig("proretset", "ReturnsSet"),
            ColumnConfig("provolatile", "Volatility"),
            ColumnConfig("proparallel", "ParallelSafety"),
            ColumnConfig("pronargdefaults", "ParameterDefaultCount"),
            ColumnConfig("prorettype", "ReturnTypeId"),
            ColumnConfig("proargtypes", "InputParameterTypeIds"),
            ColumnConfig("proallargtypes", "AllParameterTypeIds"),
            ColumnConfig("proargmodes", "ParameterModes"),
            ColumnConfig("proargnames", "ParameterNames"),
            ColumnConfig("protrftypes", "TransformTypeIds"),
            ColumnConfig("prosrc", "BodySource"),
            ColumnConfig("probin", "LibraryName"),
            ColumnConfig("proconfig", "Settings"),
        ],
        schemas_join=_namespace_join("pronamespace"),
    ),
    "PG_TRIGGER": TableConfig(
        table_name="pg_trigger",
        schema_name="pg_catalog",
        base_name_override="Trigger",
        key_properties=["TriggerId"],
        column_configs=[
            ColumnConfig("oid", "TriggerId"),
            ColumnConfig("tgrelid", "RelationId"),
            ColumnConfig("tgparentid", "ParentTriggerId"),
            ColumnConfig("tgname", "Name"),
            ColumnConfig("tgfoid", "FunctionId"),
            ColumnConfig("tgtype", "TriggerTypeFlags"),
            ColumnConfig("tgenabled", "EnabledMode"),
            ColumnConfig("tgconstrrelid", "ReferencedRelationId"),
            ColumnConfig("tgconstraint", "ConstraintId"),
            ColumnConfig("tgdeferrable", "IsDeferrable"),
            ColumnConfig("tginitdeferred", "IsInitiallyDeferred"),
            ColumnConfig("tgattr", "UpdateColumnNumbers"),
            ColumnConfig("tgargs", "ArgumentBytes"),
            ColumnConfig("tgnargs", "ArgumentCount"),
            ColumnConfig(
                "tgqual",
                "HasWhenClause",
                nullable_override=False,
                query_template="t.tgqual IS NOT NULL",
                projected_type="bool",
            ),
            ColumnConfig("tgoldtable", "OldTransitionTableName"),
            ColumnConfig("tgnewtable", "NewTransitionTableName"),
        ],
        schemas_join=_class_join("tgrelid"),
        additional_predicate="NOT t.tgisinternal",
    ),
    "PG_REWRITE": TableConfig(
        table_name="pg_rewrite",
        schema_name="pg_catalog",
        base_name_override="RewriteRule",
        key_properties=["RuleId"],
        column_configs=[
            ColumnConfig("oid", "RuleId"),
            ColumnConfig("rulename", "Name"),
            ColumnConfig("ev_class", "RelationId"),
            ColumnConfig("ev_type", "CommandKind"),
            ColumnConfig("ev_enabled", "EnabledMode"),
            ColumnConfig("is_instead", "IsInstead"),
        ],
        schemas_join=_class_join("ev_class"),
    ),
    "PG_DEPEND": TableConfig(
        table_name="pg_depend",
        schema_name="pg_catalog",
        base_name_override="Dependency",
        key_properties=[
            "ObjectClassId",
            "ObjectId",
            "ObjectSubId",
            "ReferencedObjectClassId",
            "ReferencedObjectId",
            "ReferencedObjectSubId",
            "DependencyKind",
        ],
        column_configs=[
            ColumnConfig("classid", "ObjectClassId"),
            ColumnConfig("objid", "ObjectId"),
            ColumnConfig("objsubid", "ObjectSubId"),
            ColumnConfig("refclassid", "ReferencedObjectClassId"),
            ColumnConfig("refobjid", "ReferencedObjectId"),
            ColumnConfig("refobjsubid", "ReferencedObjectSubId"),
            ColumnConfig("deptype", "DependencyKind"),
        ],
        distinct=True,
        data_query_template=_SCOPED_OBJECTS + """SELECT {columns} FROM {table}
WHERE (t.classid, t.objid) IN (SELECT class_id, object_id FROM scoped_objects)
OR    (t.refclassid, t.refobjid) IN (SELECT class_id, object_id FROM scoped_objects)
{order_by}""",
    ),
    "PG_DESCRIPTION": TableConfig(
        table_name="pg_description",
        schema_name="pg_catalog",
        base_name_override="ObjectComment",
        key_properties=["ObjectId", "ObjectClassId", "ObjectSubId"],
        column_configs=[
            ColumnConfig("objoid", "ObjectId"),
            ColumnConfig("classoid", "ObjectClassId"),
            ColumnConfig("objsubid", "ObjectSubId"),
            ColumnConfig("description", "Comment"),
        ],
        data_query_template=_SCOPED_OBJECTS + """SELECT {columns} FROM {table}
WHERE (t.classoid, t.objoid) IN (SELECT class_id, object_id FROM scoped_objects)
{order_by}""",
    ),
    "PG_COLLATION": TableConfig(
        table_name="pg_collation",
        schema_name="pg_catalog",
        base_name_override="Collation",
        key_properties=["CollationId"],
        column_configs=[
            ColumnConfig("oid", "CollationId"),
            ColumnConfig("collname", "Name"),
            ColumnConfig("collnamespace", "SchemaId"),
            ColumnConfig("collowner", "OwnerId"),
            ColumnConfig("collprovider", "Provider"),
            ColumnConfig("collisdeterministic", "IsDeterministic"),
            ColumnConfig("collencoding", "EncodingId"),
            ColumnConfig("collcollate", "CollateLocale"),
            ColumnConfig("collctype", "CharacterClassificationLocale"),
            # PostgreSQL 17 renamed colliculocale to colllocale; 16 added collicurules.
            # Reading them through the row's JSON keeps one projection valid on 15-19.
            ColumnConfig(
                "colllocale",
                "Locale",
                query_template=(
                    "COALESCE(pg_catalog.to_jsonb(t) ->> 'colllocale', pg_catalog.to_jsonb(t) ->> 'colliculocale')"
                ),
            ),
            ColumnConfig(
                "collicurules",
                "IcuRules",
                query_template="pg_catalog.to_jsonb(t) ->> 'collicurules'",
            ),
            ColumnConfig("collversion", "Version"),
        ],
        schemas_join=_namespace_join("collnamespace"),
    ),
    "PG_ENUM": TableConfig(
        table_name="pg_enum",
        schema_name="pg_catalog",
        base_name_override="EnumLabel",
        key_properties=["EnumLabelId"],
        column_configs=[
            ColumnConfig("oid", "EnumLabelId"),
            ColumnConfig("enumtypid", "DataTypeId"),
            ColumnConfig("enumsortorder", "SortOrder"),
            ColumnConfig("enumlabel", "Label"),
        ],
        schemas_join=_type_join("enumtypid"),
    ),
    "PG_SEQUENCE": TableConfig(
        table_name="pg_sequence",
        schema_name="pg_catalog",
        base_name_override="Sequence",
        key_properties=["SequenceId"],
        column_configs=[
            ColumnConfig("seqrelid", "SequenceId"),
            ColumnConfig("seqtypid", "DataTypeId"),
            ColumnConfig("seqstart", "StartValue"),
            ColumnConfig("seqincrement", "Increment"),
            ColumnConfig("seqmax", "MaximumValue"),
            ColumnConfig("seqmin", "MinimumValue"),
            ColumnConfig("seqcache", "CacheSize"),
            ColumnConfig("seqcycle", "IsCyclic"),
        ],
        schemas_join=_class_join("seqrelid"),
    ),
    "PG_ATTRDEF": TableConfig(
        table_name="pg_attrdef",
        schema_name="pg_catalog",
        base_name_override="ColumnExpression",
        key_properties=["ExpressionId"],
        column_configs=[
            ColumnConfig("oid", "ExpressionId"),
            ColumnConfig("adrelid", "RelationId"),
            ColumnConfig("adnum", "ColumnNumber"),
        ],
        schemas_join=_class_join("adrelid"),
    ),
    "PG_AM": TableConfig(
        table_name="pg_am",
        schema_name="pg_catalog",
        base_name_override="AccessMethod",
        key_properties=["AccessMethodId"],
        column_configs=[
            ColumnConfig("oid", "AccessMethodId"),
            ColumnConfig("amname", "Name"),
            ColumnConfig(
                "amhandler",
                "HandlerFunctionId",
                query_template="t.amhandler::oid",
                projected_type="oid",
            ),
            ColumnConfig("amtype", "AccessMethodKind"),
        ],
        filter_by_schema=False,
    ),
    "PG_RANGE": TableConfig(
        table_name="pg_range",
        schema_name="pg_catalog",
        base_name_override="RangeType",
        key_properties=["DataTypeId"],
        column_configs=[
            ColumnConfig("rngtypid", "DataTypeId"),
            ColumnConfig("rngsubtype", "SubtypeId"),
            ColumnConfig("rngmultitypid", "MultirangeTypeId"),
            ColumnConfig("rngcollation", "CollationId"),
            ColumnConfig("rngsubopc", "OperatorClassId"),
            ColumnConfig(
                "rngcanonical",
                "CanonicalFunctionId",
                query_template="t.rngcanonical::oid",
                projected_type="oid",
            ),
            ColumnConfig(
                "rngsubdiff",
                "SubtypeDifferenceFunctionId",
                query_template="t.rngsubdiff::oid",
                projected_type="oid",
            ),
        ],
        schemas_join=_type_join("rngtypid"),
    ),
    "PG_INHERITS": TableConfig(
        table_name="pg_inherits",
        schema_name="pg_catalog",
        base_name_override="RelationInheritance",
        key_properties=["RelationId", "SequenceNumber"],
        column_configs=[
            ColumnConfig("inhrelid", "RelationId"),
            ColumnConfig("inhparent", "ParentRelationId"),
            ColumnConfig("inhseqno", "SequenceNumber"),
            ColumnConfig("inhdetachpending", "IsDetachPending"),
        ],
        schemas_join=_class_join("inhrelid"),
    ),
    "PG_PARTITIONED_TABLE": TableConfig(
        table_name="pg_partitioned_table",
        schema_name="pg_catalog",
        base_name_override="PartitionedTable",
        key_properties=["RelationId"],
        column_configs=[
            ColumnConfig("partrelid", "RelationId"),
            ColumnConfig("partstrat", "Strategy"),
            ColumnConfig("partdefid", "DefaultPartitionId"),
        ],
        schemas_join=_class_join("partrelid"),
    ),
    "PG_EXTENSION": TableConfig(
        table_name="pg_extension",
        schema_name="pg_catalog",
        base_name_override="Extension",
        key_properties=["ExtensionId"],
        column_configs=[
            ColumnConfig("oid", "ExtensionId"),
            ColumnConfig("extname", "Name"),
            ColumnConfig("extnamespace", "SchemaId"),
        ],
        filter_by_schema=False,
    ),
    "PG_LANGUAGE": TableConfig(
        table_name="pg_language",
        schema_name="pg_catalog",
        base_name_override="RoutineLanguage",
        key_properties=["LanguageId"],
        column_configs=[
            ColumnConfig("oid", "LanguageId"),
            ColumnConfig("lanname", "Name"),
        ],
        filter_by_schema=False,
    ),
    "PG_TABLESPACE": TableConfig(
        table_name="pg_tablespace",
        schema_name="pg_catalog",
        base_name_override="Tablespace",
        key_properties=["TablespaceId"],
        column_configs=[
            ColumnConfig("oid", "TablespaceId"),
            ColumnConfig("spcname", "Name"),
        ],
        filter_by_schema=False,
    ),
    "PG_ROLES": TableConfig(
        table_name="pg_roles",
        schema_name="pg_catalog",
        base_name_override="Role",
        key_properties=["RoleId"],
        column_configs=[
            ColumnConfig("oid", "RoleId"),
            ColumnConfig("rolname", "Name"),
        ],
        filter_by_schema=False,
    ),
    "PG_POLICY": TableConfig(
        table_name="pg_policy",
        schema_name="pg_catalog",
        base_name_override="Policy",
        key_properties=["PolicyId"],
        column_configs=[
            ColumnConfig("oid", "PolicyId"),
            ColumnConfig("polname", "Name"),
            ColumnConfig("polrelid", "RelationId"),
            ColumnConfig("polcmd", "Command"),
            ColumnConfig("polpermissive", "IsPermissive"),
            ColumnConfig("polroles", "RoleIds"),
        ],
        schemas_join=_class_join("polrelid"),
    ),
    "PG_OPCLASS": TableConfig(
        table_name="pg_opclass",
        schema_name="pg_catalog",
        base_name_override="OperatorClass",
        key_properties=["OperatorClassId"],
        column_configs=[
            ColumnConfig("oid", "OperatorClassId"),
            ColumnConfig("opcname", "Name"),
            ColumnConfig("opcnamespace", "SchemaId"),
            ColumnConfig("opcmethod", "AccessMethodId"),
            ColumnConfig("opcintype", "InputTypeId"),
            ColumnConfig("opcdefault", "IsDefault"),
        ],
        data_query_template=(
            "SELECT {columns} FROM {table}"
            " JOIN pg_catalog.pg_namespace AS n ON n.oid = t.opcnamespace"
            " WHERE n.nspname IN ('pg_catalog', {schemas}) {order_by}"
        ),
    ),
}

POSTGRES_CONFIGS = list(_POSTGRES_CONFIGS.values())
