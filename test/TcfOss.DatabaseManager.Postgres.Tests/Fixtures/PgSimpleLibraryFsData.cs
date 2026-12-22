namespace TcfOss.DatabaseManager.Postgres.Tests.Fixtures;

public static class PgSimpleLibraryFsData
{
    public static Dictionary<string, string> GetData(
        string? bookOverride = null,
        string? contributorOverride = null,
        string? bookAuthorsOverride = null,
        string? usersOverride = null,
        string? rentalsOverride = null
    )
    {
        return new Dictionary<string, string>
        {
            { "/fake/path/to/schema1/books.sql", bookOverride ?? BookText },
            { "/fake/path/to/schema1/contributors.sql", contributorOverride ?? ContributorText },
            { "/fake/path/to/schema1/book_authors.sql", bookAuthorsOverride ?? BookAuthorsText },
            { "/fake/path/to/schema1/books_with_authors.sql", BooksWithAuthors },
            { "/fake/path/to/schema2/subdir/users.sql", usersOverride ?? UsersText },
            { "/fake/path/to/schema2/rentals.sql", rentalsOverride ?? RentalsText },
            { "/fake/path/to/schema1/books_with_rentals.sql", BooksWithRentals }
        };
    }

    private const string BookText = @"
        CREATE TABLE books (
            book_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            title VARCHAR(255) NOT NULL,
            published_date DATE,
            CONSTRAINT pk_books PRIMARY KEY (book_id)
        );
    ";

    private const string ContributorText = @"
        CREATE TABLE contributors (
            contributor_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            name VARCHAR(255) NOT NULL,
            CONSTRAINT pk_contributors PRIMARY KEY (contributor_id)
        );
    ";

    private const string BookAuthorsText = @"
        CREATE TABLE book_authors (
            book_id INT NOT NULL,
            contributor_id INT NOT NULL,
            CONSTRAINT pk_book_authors PRIMARY KEY (book_id, contributor_id),
            CONSTRAINT fk_book_authors_book_id FOREIGN KEY (book_id) REFERENCES schema1.books(book_id),
            CONSTRAINT fk_book_authors_contributor_id FOREIGN KEY (contributor_id) REFERENCES schema1.contributors(contributor_id)
        );

        CREATE INDEX idx_book_authors_contributor_id ON schema1.book_authors (contributor_id);
    ";

    private const string BooksWithAuthors = @"
        CREATE VIEW books_with_authors AS
        SELECT
            b.book_id,
            b.title,
            c.contributor_id,
            c.name
        FROM schema1.books b
        INNER JOIN schema1.book_authors ba
            ON b.book_id = ba.book_id
        INNER JOIN schema1.contributors c
            ON ba.contributor_id = c.contributor_id;
    ";

    private const string UsersText = @"
        CREATE TABLE users (
            user_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            username VARCHAR(100) NOT NULL,
            email VARCHAR(255) NOT NULL,
            CONSTRAINT pk_users PRIMARY KEY (user_id),
            CONSTRAINT uc_users_email UNIQUE (email),
            CONSTRAINT uc_users_username UNIQUE (username)
        );
    ";

    private const string RentalsText = @"
        CREATE TABLE rentals (
            rental_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            user_id INT NOT NULL,
            book_id INT NOT NULL,
            rental_date DATE NOT NULL,
            return_date DATE,
            CONSTRAINT pk_rentals PRIMARY KEY (rental_id),
            CONSTRAINT fk_rentals_user_id FOREIGN KEY (user_id) REFERENCES schema2.users(user_id),
            CONSTRAINT fk_rentals_book_id FOREIGN KEY (book_id) REFERENCES schema1.books(book_id)
        );

        CREATE INDEX idx_rentals_user_id ON schema2.rentals (user_id);
        CREATE INDEX idx_rentals_book_id ON schema2.rentals (book_id);
    ";

    private const string BooksWithRentals = @"
        CREATE MATERIALIZED VIEW books_with_rentals AS
        SELECT
            b.book_id,
            b.title,
            r.rental_id,
            r.user_id,
            r.rental_date,
            r.return_date
        FROM schema1.books b
        INNER JOIN schema2.rentals r
            ON b.book_id = r.book_id;
    ";
}
