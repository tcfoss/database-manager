CREATE TABLE library_catalog.book_edition
(
    book_id integer NOT NULL REFERENCES library_catalog.book (book_id),
    format library_catalog.book_format NOT NULL,
    imprint library_catalog.imprint,
    accession_code library_catalog.accession_code NOT NULL
        DEFAULT ('ACC-' || nextval('library_catalog.accession_number')::text),
    retired_on date,
    PRIMARY KEY (book_id, format)
);

CREATE UNIQUE INDEX idx_active_edition_accession
    ON library_catalog.book_edition (accession_code)
    WHERE retired_on IS NULL;

COMMENT ON TABLE library_catalog.book_edition IS 'Physical and digital editions of a catalog title.';
COMMENT ON COLUMN library_catalog.book_edition.retired_on IS 'Date the edition left circulation; null while it circulates.';
