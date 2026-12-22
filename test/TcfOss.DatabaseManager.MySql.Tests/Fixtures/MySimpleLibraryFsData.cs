namespace TcfOss.DatabaseManager.MySql.Tests.Fixtures;

public static class MySimpleLibraryFsData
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
            { "/fake/path/to/schema2/subdir/users.sql", usersOverride ?? UsersText },
            { "/fake/path/to/schema2/rentals.sql", rentalsOverride ?? RentalsText }
        };
    }

    private const string BookText = @"
        CREATE TABLE books (
            book_id INT NOT NULL AUTO_INCREMENT,
            title VARCHAR(255) NOT NULL,
            published_date DATE,
            PRIMARY KEY (book_id)
        );
    ";

    private const string ContributorText = @"
        CREATE TABLE contributors (
            contributor_id INT NOT NULL AUTO_INCREMENT,
            name VARCHAR(255) NOT NULL,
            PRIMARY KEY (contributor_id)
        );
    ";

    private const string BookAuthorsText = @"
        CREATE TABLE book_authors (
            book_id INT NOT NULL,
            contributor_id INT NOT NULL,
            PRIMARY KEY (book_id, contributor_id),
            INDEX idx_book_authors_contributor_id (contributor_id),
            CONSTRAINT fk_book_authors_book_id FOREIGN KEY (book_id) REFERENCES books(book_id),
            CONSTRAINT fk_book_authors_contributor_id FOREIGN KEY (contributor_id) REFERENCES contributors(contributor_id)
        );
    ";

    private const string UsersText = @"
        CREATE TABLE users (
            user_id INT NOT NULL AUTO_INCREMENT,
            username VARCHAR(100) NOT NULL,
            email VARCHAR(255) NOT NULL,
            PRIMARY KEY (user_id),
            CONSTRAINT uc_users_email UNIQUE (email),
            CONSTRAINT uc_users_username UNIQUE (username)
        );
    ";

    private const string RentalsText = @"
        CREATE TABLE rentals (
            rental_id INT NOT NULL AUTO_INCREMENT,
            user_id INT NOT NULL,
            book_id INT NOT NULL,
            rental_date DATE NOT NULL,
            return_date DATE,
            PRIMARY KEY (rental_id),
            INDEX idx_rentals_user_id (user_id),
            INDEX idx_rentals_book_id (book_id),
            CONSTRAINT fk_rentals_user_id FOREIGN KEY (user_id) REFERENCES users(user_id),
            CONSTRAINT fk_rentals_book_id FOREIGN KEY (book_id) REFERENCES schema1.books(book_id)
        );
    ";
}
