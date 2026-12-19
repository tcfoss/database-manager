CREATE TYPE library_catalog.imprint AS
(
    publisher text COLLATE library_catalog.catalog_title,
    location text
);
