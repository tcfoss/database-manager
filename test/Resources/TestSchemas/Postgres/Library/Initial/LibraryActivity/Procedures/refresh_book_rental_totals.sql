CREATE PROCEDURE library_activity.refresh_book_rental_totals()
LANGUAGE plpgsql
AS $$
BEGIN
    REFRESH MATERIALIZED VIEW library_activity.book_rental_totals;
END;
$$;
