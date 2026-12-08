using System.Globalization;
using TcfOss.DatabaseManager.Core.Extensions;
using TcfOss.DatabaseManager.Core.IO;

#pragma warning disable CA1716 // Identifiers should not match keywords

namespace TcfOss.DatabaseManager.Core.Common;

public abstract record Value() : IWriteSql
{
    public abstract void ToSql(SqlTextWriter writer);

    /// <param name="Value">Printable SQL contents, excluding the literal's delimiters and prefix.</param>
    public abstract record StringBasedValue(string Value) : Value
    {
        public virtual string GetDecodedText()
        {
            return Value;
        }
    }

    public record Boolean(bool Value) : Value
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write(Value ? "TRUE" : "FALSE");
        }
    }

    public record Null() : Value
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"NULL");
        }
    }

    public record Number(string Value, bool IsLong) : StringBasedValue(Value)
    {
        public override string GetDecodedText()
        {
            return DecimalText;
        }

        protected Number(Number original) : base(original)
        {
            IsLong = original.IsLong;
        }

        [Newtonsoft.Json.JsonIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string DecimalText => field ??= NumericText.ToDecimal(Value);

        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"{Value}");
            if (IsLong)
            {
                writer.Write("L");
            }
        }

        public int? AsInt()
        {
            if (int.TryParse(DecimalText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
            {
                return val;
            }
            return null;
        }

        public virtual bool Equals(Number? other)
        {
            return other != null && base.Equals(other) && IsLong == other.IsLong;
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(base.GetHashCode(), IsLong);
        }
    }

    /// <param name="Value">Encoded SQL contents, excluding the surrounding quotation marks.</param>
    public record SingleQuotedString(string Value) : StringBasedValue(Value)
    {
        /// <summary>Decodes doubled apostrophes.</summary>
        public override string GetDecodedText()
        {
            return Value.Replace("''", "'", StringComparison.Ordinal);
        }

        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write($"'{Value}'");
        }

        /// <summary>Encodes standard SQL apostrophes; leaves backslashes unchanged.</summary>
        public static SingleQuotedString FromDecoded(string value)
        {
            return new SingleQuotedString(value.EscapeSingleQuotedString());
        }
    }

    /// <param name="Value">Encoded SQL contents, excluding the N prefix and surrounding quotation marks.</param>
    public record NationalStringLiteral(string Value) : StringBasedValue(Value)
    {
        public override string GetDecodedText()
        {
            return Value.Replace("''", "'", StringComparison.Ordinal);
        }

        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write($"N'{Value}'");
        }

        /// <summary>Encodes standard SQL apostrophes; leaves backslashes unchanged.</summary>
        public static NationalStringLiteral FromDecoded(string value)
        {
            return new NationalStringLiteral(value.EscapeSingleQuotedString());
        }
    }

    /// <param name="Value">Encoded SQL contents, excluding the surrounding dollar quotes.</param>
    public record DollarQuotedString(string Value) : StringBasedValue(Value)
    {
        public string Tag { get; init; } = "";

        public virtual bool Equals(DollarQuotedString? other)
        {
            // Tag is excluded from equality contract
            return other != null && base.Equals(other);
        }

        public override int GetHashCode()
        {
            return base.GetHashCode();
        }

        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write($"${Tag}${Value}${Tag}$");
        }
    }

    public record EscapeString(string Value) : StringBasedValue(Value)
    {
        public override string GetDecodedText()
        {
            return DecodedValue;
        }

        protected EscapeString(EscapeString original) : base(original)
        {
        }

        /// <summary>
        /// Gets the cached decoded contents, interpreting numeric byte escapes as UTF-8.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string DecodedValue => field ??= PgStringDecoders.DecodeEscapeString(Value);

        public virtual bool Equals(EscapeString? other)
        {
            return other != null && base.Equals(other);
        }

        public override int GetHashCode()
        {
            return base.GetHashCode();
        }

        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write($"E'{Value}'");
        }
    }

    public record UnicodeString(string Value) : StringBasedValue(Value)
    {
        public override string GetDecodedText()
        {
            return DecodedValue;
        }

        public char? EscapeCharacter { get; init; }

        protected UnicodeString(UnicodeString original) : base(original)
        {
            EscapeCharacter = original.EscapeCharacter;
        }

        [Newtonsoft.Json.JsonIgnore]
        [System.Text.Json.Serialization.JsonIgnore]
        public string DecodedValue => field ??= PgStringDecoders.DecodeUnicodeString(Value, EscapeCharacter ?? '\\');

        public virtual bool Equals(UnicodeString? other)
        {
            return other != null && base.Equals(other) && EscapeCharacter == other.EscapeCharacter;
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(base.GetHashCode(), EscapeCharacter);
        }

        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write($"U&'{Value}'");
            if (EscapeCharacter is { } escape)
            {
                writer.Write($" UESCAPE '{escape}'");
            }
        }
    }

    public record BitString(string Value, bool IsHexadecimal = false) : StringBasedValue(Value)
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write($"{(IsHexadecimal ? 'X' : 'B')}'{Value}'");
        }
    }

    public record HexString(string Value) : StringBasedValue(Value)
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"X'{Value}'");
        }
    }
}
