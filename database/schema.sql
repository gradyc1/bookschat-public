-- Run this against your Heroku MySQL (JawsDB / ClearDB) before seed.sql.

CREATE TABLE books (
  id INT AUTO_INCREMENT PRIMARY KEY,
  title VARCHAR(255) NOT NULL,
  author VARCHAR(255) NOT NULL,
  genre VARCHAR(100),
  themes VARCHAR(500),
  description TEXT,
  pages INT,
  avg_rating DECIMAL(3,2),
  year INT
);

CREATE TABLE user_list (
  id INT AUTO_INCREMENT PRIMARY KEY,
  book_id INT NOT NULL,
  status ENUM('to_read','reading','read') DEFAULT 'to_read',
  user_rating INT,
  date_added DATETIME DEFAULT CURRENT_TIMESTAMP,
  FOREIGN KEY (book_id) REFERENCES books(id)
);
