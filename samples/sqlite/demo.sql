-- Demo schema for SQLite: a small shop with enough rows to make full scans visible.
-- Create the database with:  sqlite3 demo.db < samples/sqlite/demo.sql

CREATE TABLE customers (
    id            INTEGER PRIMARY KEY,
    name          TEXT    NOT NULL,
    email         TEXT    NOT NULL UNIQUE,
    password_hash TEXT    NOT NULL,
    country       TEXT    NOT NULL,
    created_at    TEXT    NOT NULL
);

CREATE TABLE products (
    id    INTEGER PRIMARY KEY,
    sku   TEXT    NOT NULL UNIQUE,
    name  TEXT    NOT NULL,
    price REAL    NOT NULL
);

CREATE TABLE orders (
    id          INTEGER PRIMARY KEY,
    customer_id INTEGER NOT NULL REFERENCES customers (id) ON DELETE CASCADE,
    status      TEXT    NOT NULL,
    total       REAL    NOT NULL,
    created_at  TEXT    NOT NULL
);

CREATE TABLE order_items (
    order_id   INTEGER NOT NULL REFERENCES orders (id) ON DELETE CASCADE,
    product_id INTEGER NOT NULL REFERENCES products (id),
    quantity   INTEGER NOT NULL,
    unit_price REAL    NOT NULL,
    PRIMARY KEY (order_id, product_id)
);

CREATE INDEX ix_orders_customer_id ON orders (customer_id);

WITH RECURSIVE seq (n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM seq WHERE n < 500)
INSERT INTO customers (id, name, email, password_hash, country, created_at)
SELECT n,
       'Customer ' || n,
       'customer' || n || '@example.com',
       'pbkdf2$' || printf('%032d', n),
       CASE n % 4 WHEN 0 THEN 'BR' WHEN 1 THEN 'PT' WHEN 2 THEN 'US' ELSE 'DE' END,
       date('2025-01-01', '+' || (n % 365) || ' days')
FROM seq;

WITH RECURSIVE seq (n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM seq WHERE n < 50)
INSERT INTO products (id, sku, name, price)
SELECT n, 'SKU-' || printf('%04d', n), 'Product ' || n, (n % 20) * 5 + 9.9
FROM seq;

WITH RECURSIVE seq (n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM seq WHERE n < 5000)
INSERT INTO orders (id, customer_id, status, total, created_at)
SELECT n,
       (n % 500) + 1,
       CASE n % 5 WHEN 0 THEN 'pending' WHEN 1 THEN 'paid' WHEN 2 THEN 'shipped' WHEN 3 THEN 'delivered' ELSE 'cancelled' END,
       (n % 997) + 0.99,
       datetime('2025-01-01', '+' || (n % 8760) || ' hours')
FROM seq;

INSERT INTO order_items (order_id, product_id, quantity, unit_price)
SELECT o.id, (o.id % 50) + 1, (o.id % 3) + 1, p.price
FROM orders AS o
JOIN products AS p ON p.id = (o.id % 50) + 1;
