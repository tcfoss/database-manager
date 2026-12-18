"""Shared server-side queries whose results are recorded as test data."""

import re
import textwrap
from pathlib import Path

import attrs

import dbman_dev.code_generation.data_types as dt
import dbman_dev.code_generation.table_config as tc

SCHEMAS_PARAMETER = "@schemas"
_PARAMETER_PATTERN = re.compile(r"@[A-Za-z_]\w*")
_CS_CONSTANT_PATTERN = re.compile(
    r'\bconst\s+string\s+(?P<name>\w+)\s*=\s*'
    r'(?:"""[ \t]*\n(?P<raw>.*?)\n[ \t]*"""|"(?P<plain>[^"\\\n]*)")\s*;',
    re.DOTALL,
)


@attrs.frozen
class RecordedColumn:
    """A result column and the C# property that receives it."""

    column_name: str
    property_name: str
    data_type: dt.DataTypeBase


@attrs.frozen
class RecordedQueryConfig:
    """A query shared with the live repository; the generator records its results.

    The SQL is a ``const string`` in a C# source file. Its only parameter is the
    ``@schemas`` text array, which both Npgsql and the generator bind by name. The setup
    constants are statements run first in the same transaction.
    """

    source_path: Path
    query_name: str
    setup_names: tuple[str, ...]
    model_name: str
    model_namespace: str
    columns: tuple[RecordedColumn, ...]

    def load_setup(self) -> list[str]:
        """Read the setup statements from the C# source."""
        constants = self._read_constants()
        return [constants[name] for name in self.setup_names]

    def load_sql(self) -> str:
        """Read the shared SQL and convert its parameter to psycopg's named style."""
        return to_psycopg(self._read_constants()[self.query_name], self.query_name)

    def _read_constants(self) -> dict[str, str]:
        constants = read_cs_constants(self.source_path.read_text(encoding="utf-8"))
        missing = [n for n in (self.query_name, *self.setup_names) if n not in constants]
        if missing:
            raise ValueError(f"{self.source_path.name}: missing string constants {missing}")
        return constants

    def to_model(self) -> tc.ModelConfig:
        """Describe the recorded rows as a model so the data writer can emit them."""
        return tc.ModelConfig(
            table_name=self.query_name,
            schema_name="",
            model_name=self.model_name,
            config_name="",
            fields=[
                tc.FieldConfig(
                    column_name=column.column_name,
                    property_name=column.property_name,
                    data_type=column.data_type,
                )
                for column in self.columns
            ],
        )


def read_cs_constants(source: str) -> dict[str, str]:
    """Return the ``const string`` values in C# source, keyed by name.

    Supports single-line regular literals without escapes and multi-line raw literals
    delimited by exactly three quotes, whose common indentation is removed.
    """
    constants: dict[str, str] = {}
    for match in _CS_CONSTANT_PATTERN.finditer(source):
        raw = match.group("raw")
        constants[match.group("name")] = (
            textwrap.dedent(raw) if raw is not None else match.group("plain")
        )
    return constants


def to_psycopg(sql: str, name: str) -> str:
    """Rewrite the shared ``@schemas`` parameter as a psycopg placeholder.

    Raises ValueError for any other parameter or a literal percent sign, which psycopg
    would misinterpret.
    """
    if "%" in sql:
        raise ValueError(f"{name}: shared SQL must not contain '%'")
    parameters = set(_PARAMETER_PATTERN.findall(sql))
    if parameters != {SCHEMAS_PARAMETER}:
        raise ValueError(
            f"{name}: shared SQL must use exactly the {SCHEMAS_PARAMETER} parameter,"
            f" found {sorted(parameters)}"
        )
    return sql.replace(SCHEMAS_PARAMETER, "%(schemas)s")
