using System.Text;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Resources;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;

namespace TcfOss.DatabaseManager.Core.Errors;

public class DefinitionException(string message, SourceRef? sourceRef = null) : SourcedException(GetMessage(message), sourceRef)
{
    public class UniqueColumn(ColumnIdentifier identifier, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(identifier), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Table_UniqueOnColumn);
    }

    public class CheckColumn(ColumnIdentifier identifier, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(identifier), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Table_CheckOnColumn);
    }

    public class TableConstraintNameRequired(string constraintType, string tableName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(constraintType, tableName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Table_UnnamedConstraint);
    }

    public class DomainConstraintNameRequired(string constraintType, string domainName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(constraintType, domainName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Domain_UnnamedConstraint);
    }

    public class UnresolvedShellType(ObjectIdentifier typeName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(typeName), sourceRef)
    {
        public ObjectIdentifier TypeName { get; } = typeName;

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Type_UnresolvedShell);
    }

    public class PseudoTypeInStoredDefinition(DataType dataType, ObjectIdentifier owner, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(dataType.ToSql(), owner), sourceRef)
    {
        public DataType DataType { get; } = dataType;
        public ObjectIdentifier Owner { get; } = owner;

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_PseudoTypeInStoredDefinition);
    }

    public class TableUniqueConflictingNames(string tableName, string constraintName, string indexName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(tableName, constraintName, indexName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Table_Unique_ConflictingNames);
    }

    public class CreateTableAsSelect(string tableName, SourceRef? sourceRef)
        : DefinitionException(s_compositeFormat.Apply(tableName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Table_SelectAs);
    }

    public class TempTable(string tableName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(tableName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_TempTable);
    }

    public class MissingTableColumns(string tableName, SourceRef? sourceRef)
        : DefinitionException(s_compositeFormat.Apply(tableName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Table_NoColumns);
    }

    public class TempView(string viewName, SourceRef? sourceRef)
        : DefinitionException(s_compositeFormat.Apply(viewName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_TempView);
    }

    public class ViewSelectUnexpectedItem(string? viewName, object item, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(viewName, item), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_View_UnexpectedSelectItem);
    }
    public class ViewSelectWildcard(string? viewName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(viewName), sourceRef)
    {
        public ViewSelectWildcard(ObjectIdentifier? viewName, SourceRef? sourceRef = null)
            : this(viewName?.ToString(), sourceRef)
        { }

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_View_SelectWildcard);
    }

    public class ViewSelectWithoutAlias(string? viewName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(viewName), sourceRef)
    {
        public ViewSelectWithoutAlias(ObjectIdentifier? viewName, SourceRef? sourceRef = null)
            : this(viewName?.ToString(), sourceRef) { }

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_View_SelectWithoutAlias);
    }

    public class ViewNonUniqueSelectionName(string? viewName, string? name, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(viewName, name), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_View_NonUniqueSelection);
    }

    public class ViewOutputColumnCount(ObjectIdentifier name, int declared, int actual, SourceRef? sourceRef)
        : DefinitionException(s_compositeFormat.Apply(name, declared, actual), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_View_OutputColumnCount);
    }

    public class ViewQueryColumnCount(ObjectIdentifier name, SourceRef? sourceRef)
        : DefinitionException(s_compositeFormat.Apply(name), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_View_QueryColumnCount);
    }

    public class ViewInvalidOptionValue(ObjectIdentifier name, string option, SourceRef? sourceRef)
        : DefinitionException(s_compositeFormat.Apply(name, option), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_View_InvalidOptionValue);
    }

    public class NotLiteralEventDate(string eventName, string givenDate, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(eventName, givenDate), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Event_NonLiteralDate);
    }

    public class MissingDefiner(string objectType, string objectName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(objectType, objectName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_ObjectNoDefiner);
    }

    public class ImplicitDefiner(string objectType, string objectName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(objectType, objectName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_ObjectImplicitDefiner);
    }

    public class MissingSecurityContext(string objectType, string objectName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(objectType, objectName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_ObjectNoSecurityContext);
    }

    public class RoutineSettingFromCurrent(ObjectIdentifier routine, ObjectName setting, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(routine, setting), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_RoutineSettingFromCurrent);
    }

    public class TriggerOrderViaPrecedes(string triggerName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(triggerName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Trigger_PrecedesUnsupported);
    }

    public class UndefinedTriggerOrder(string triggerName1, string triggerName2, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(triggerName1, triggerName2), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_Trigger_UndefinedOrder);
    }


    public class ForeignKeyNoBackingIndex(string foreignKeyId, ObjectIdentifier tableId, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(foreignKeyId, tableId), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_ForeignKeyNoBackingIndex);
    }

    public class ForeignKeyNoReferencedBackingIndex(string foreignKeyId, ObjectIdentifier tableId, ObjectIdentifier referenceTableId, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(foreignKeyId, tableId, referenceTableId), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_ForeignKeyNoReferencedBackingIndex);
    }

    public class StringAttributeMissing(Identifier columnId, ObjectIdentifier tableId, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(columnId, tableId), sourceRef)
    {
        public StringAttributeMissing(ColumnIdentifier columnId, SourceRef? sourceRef = null)
            : this(columnId.ToSimpleIdentifier(), columnId.Table, sourceRef) { }

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_DataTypeStringAttributeMissing);
    }

    public class StringAttributeCharacterSetMissing(Identifier columnId, ObjectIdentifier tableId, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(columnId, tableId), sourceRef)
    {
        public StringAttributeCharacterSetMissing(ColumnIdentifier columnId, SourceRef? sourceRef = null)
            : this(columnId.ToSimpleIdentifier(), columnId.Table, sourceRef) { }

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_DataTypeStringNoCharacterSet);
    }

    public class StringAttributeCollationMissing(Identifier columnId, ObjectIdentifier tableId, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(columnId, tableId), sourceRef)
    {
        public StringAttributeCollationMissing(ColumnIdentifier columnId, SourceRef? sourceRef = null)
            : this(columnId.ToSimpleIdentifier(), columnId.Table, sourceRef) { }

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_DataTypeStringNoCollation);
    }

    public class StringAttributeInvalidCharacterSet(Identifier columnId, ObjectIdentifier tableId, string characterSet, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(characterSet, columnId, tableId), sourceRef)
    {
        public string CharacterSet { get; } = characterSet;

        public StringAttributeInvalidCharacterSet(ColumnIdentifier columnId, string characterSet, SourceRef? sourceRef = null)
            : this(columnId.ToSimpleIdentifier(), columnId.Table, characterSet, sourceRef) { }

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_DataTypeStringInvalidCharacterSet);
    }

    public class StringAttributeInvalidCollation(Identifier columnId, ObjectIdentifier tableId, string characterSet, string collation, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(collation, columnId, tableId, characterSet), sourceRef)
    {
        public string CharacterSet { get; } = characterSet;
        public string Collation { get; } = collation;

        public StringAttributeInvalidCollation(ColumnIdentifier columnId, string characterSet, string collation, SourceRef? sourceRef = null)
            : this(columnId.ToSimpleIdentifier(), columnId.Table, characterSet, collation, sourceRef) { }

        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_DataTypeStringInvalidCollation);
    }

    public class RoutineAlterRequiresOwnerTo(string routineKind, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(routineKind), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_RoutineAlterRequiresOwnerTo);
    }

    public class OwnerRequiresNamedRole(string objectType, string objectName, Account owner, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(objectType, objectName, owner.ToSql()), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_OwnerRequiresNamedRole);
    }

    public class InvalidReplicaIdentity(ObjectIdentifier table, Identifier index, string reason, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(table, index, reason), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_InvalidReplicaIdentity);
    }

    public class MissingOwner(string objectType, string objectName, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(objectType, objectName), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_ObjectNoOwner);
    }

    public class ConflictingOwnedSequenceOwner(ObjectIdentifier sequence, ObjectIdentifier table, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(sequence, table), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_ConflictingOwnedSequenceOwner);
    }

    public class InvalidIndexAdoption(Identifier index, ObjectIdentifier table, string reason, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(index, table, reason), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_InvalidIndexAdoption);
    }

    public class InvalidIndexAttachment(ObjectName index, ObjectName parentIndex, string reason, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(index, parentIndex, reason), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_InvalidIndexAttachment);
    }

    public class CollationCopy(ObjectIdentifier collation, ObjectName source, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(collation, source), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_CollationCopy);
    }

    public class InvalidCollation(ObjectIdentifier collation, string reason, SourceRef? sourceRef = null)
        : DefinitionException(s_compositeFormat.Apply(collation, reason), sourceRef)
    {
        private static readonly CompositeFormat s_compositeFormat = CompositeFormat.Parse(ErrorMessages.Err_Def_InvalidCollation);
    }

    private static string GetMessage(string message)
    {
        return s_errorWithType.Apply(ErrorMessages.Err_Def, message);
    }

    private static readonly CompositeFormat s_errorWithType = CompositeFormat.Parse(ErrorMessages.ErrWithType);
}
