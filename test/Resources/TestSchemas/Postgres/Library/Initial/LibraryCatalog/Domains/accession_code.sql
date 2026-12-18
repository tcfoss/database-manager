CREATE DOMAIN library_catalog.accession_code AS text
    CONSTRAINT accession_code_nonblank CHECK (length(trim(VALUE)) > 0);
