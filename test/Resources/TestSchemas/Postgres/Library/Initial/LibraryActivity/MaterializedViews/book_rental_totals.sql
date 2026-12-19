CREATE MATERIALIZED VIEW library_activity.book_rental_totals AS
SELECT log.book_id, count(log.log_id) AS rental_count
FROM library_activity.rental_log AS log
GROUP BY log.book_id
WITH NO DATA;

CREATE UNIQUE INDEX idx_book_rental_totals_book_id
    ON library_activity.book_rental_totals (book_id);
