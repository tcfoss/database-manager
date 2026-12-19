CREATE TYPE library_catalog.book_format AS ENUM ('hardcover', 'paperback', 'ebook', 'audiobook');

COMMENT ON TYPE library_catalog.book_format IS 'Formats available for a catalog edition.';
