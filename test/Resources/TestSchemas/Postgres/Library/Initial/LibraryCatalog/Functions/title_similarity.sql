CREATE FUNCTION library_catalog.title_similarity(title text, search_term text)
RETURNS real
LANGUAGE SQL
IMMUTABLE
RETURN library_catalog.similarity(title, search_term);

COMMENT ON FUNCTION library_catalog.title_similarity(text, text)
    IS 'Trigram similarity used to rank approximate catalog searches.';
