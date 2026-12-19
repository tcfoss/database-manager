#!/usr/bin/env bash
set -euo pipefail

export PGPASSWORD="${POSTGRES_PASSWORD:-password}"
# psql_args=(--host=127.0.0.1 --username="${POSTGRES_USER:-postgres}" --dbname="${POSTGRES_DB:-postgres}" --set=ON_ERROR_STOP=1)
psql_args=(--username="${POSTGRES_USER:-postgres}" --dbname="${POSTGRES_DB:-postgres}" --set=ON_ERROR_STOP=1)
psql "${psql_args[@]}" <<'SQL'
-- admin owns the managed objects by default (see DefaultOwner in database-manager.yaml).
-- BYPASSRLS lets it load the test data into tables with forced row-level security.
CREATE ROLE admin LOGIN BYPASSRLS PASSWORD 'password';
-- librarian explicitly owns a few objects and is a policy role.
CREATE ROLE librarian NOLOGIN;
GRANT librarian TO admin;
CREATE SCHEMA library_catalog AUTHORIZATION admin;
CREATE SCHEMA library_identity AUTHORIZATION admin;
CREATE SCHEMA library_activity AUTHORIZATION admin;
GRANT USAGE, CREATE ON SCHEMA library_catalog, library_identity, library_activity TO librarian;
CREATE EXTENSION pg_trgm WITH SCHEMA library_catalog;
SQL

admin_psql_args=("${psql_args[@]}" --username=admin)

for script in \
    LibraryCatalog/Collations/catalog_title.sql \
    LibraryCatalog/Types/book_format.sql \
    LibraryCatalog/Types/imprint.sql \
    LibraryCatalog/Domains/accession_code.sql \
    LibraryCatalog/Sequences/accession_number.sql \
    LibraryCatalog/Tables/book.sql \
    LibraryCatalog/Tables/book_edition.sql \
    LibraryCatalog/Tables/contributor.sql \
    LibraryCatalog/Tables/genre.sql \
    LibraryCatalog/Tables/book_author.sql \
    LibraryCatalog/Tables/book_genre.sql \
    LibraryCatalog/Tables/book_search.sql \
    LibraryCatalog/Tables/accidental_table.sql \
    LibraryIdentity/Tables/patron.sql \
    LibraryIdentity/Tables/employee.sql \
    LibraryIdentity/Tables/site_user.sql \
    LibraryActivity/Tables/active_rental.sql \
    LibraryActivity/Tables/rental_log.sql \
    LibraryActivity/Types/closure_period.sql \
    LibraryActivity/Tables/branch_closure.sql \
    LibraryActivity/Tables/branch_closure_2026.sql \
    LibraryCatalog/Triggers/genre.sql \
    LibraryCatalog/Triggers/book.sql \
    LibraryCatalog/Triggers/book_author.sql \
    LibraryCatalog/Triggers/book_genre.sql \
    LibraryActivity/Triggers/active_rental.sql \
    LibraryActivity/Views/available_books.sql \
    LibraryActivity/Functions/get_late_charge.sql \
    LibraryActivity/Functions/search_available_books.sql \
    LibraryCatalog/Functions/title_similarity.sql \
    LibraryActivity/MaterializedViews/book_rental_totals.sql \
    LibraryActivity/Procedures/refresh_book_rental_totals.sql \
    LibraryIdentity/Functions/deactivate_stale_users.sql \
    library_test_data.sql
do
    psql "${admin_psql_args[@]}" --file="/InitialSchemas/${script}"
done

psql "${admin_psql_args[@]}" <<'SQL'
CREATE TABLE library_catalog._database_manager (entry_key CHAR(36) NOT NULL, entry_type CHAR(1) NOT NULL, UNIQUE (entry_key));
CREATE TABLE library_identity._database_manager (entry_key CHAR(36) NOT NULL, entry_type CHAR(1) NOT NULL, UNIQUE (entry_key));
CREATE TABLE library_activity._database_manager (entry_key CHAR(36) NOT NULL, entry_type CHAR(1) NOT NULL, UNIQUE (entry_key));
INSERT INTO library_catalog._database_manager (entry_key, entry_type) VALUES
    ('00000000-0000-0000-0000-000000000001', 'R'),
    ('00000000-0000-0000-0000-000000000003', 'D');
INSERT INTO library_identity._database_manager (entry_key, entry_type) VALUES
    ('00000000-0000-0000-0000-000000000004', 'D');
INSERT INTO library_activity._database_manager (entry_key, entry_type) VALUES
    ('00000000-0000-0000-0000-000000000002', 'R');
SQL
