-- Demo schema for PostgreSQL, loaded by docker-compose on first start.

CREATE TABLE customers (
    id            integer PRIMARY KEY,
    name          text        NOT NULL,
    email         text        NOT NULL UNIQUE,
    password_hash text        NOT NULL,
    country       text        NOT NULL,
    created_at    timestamptz NOT NULL
);

CREATE TABLE products (
    id    integer PRIMARY KEY,
    sku   text          NOT NULL UNIQUE,
    name  text          NOT NULL,
    price numeric(10,2) NOT NULL
);

CREATE TABLE orders (
    id          integer PRIMARY KEY,
    customer_id integer       NOT NULL REFERENCES customers (id) ON DELETE CASCADE,
    status      text          NOT NULL,
    total       numeric(10,2) NOT NULL,
    created_at  timestamptz   NOT NULL
);

CREATE TABLE order_items (
    order_id   integer       NOT NULL REFERENCES orders (id) ON DELETE CASCADE,
    product_id integer       NOT NULL REFERENCES products (id),
    quantity   integer       NOT NULL,
    unit_price numeric(10,2) NOT NULL,
    PRIMARY KEY (order_id, product_id)
);

CREATE INDEX ix_orders_customer_id ON orders (customer_id);

INSERT INTO customers
SELECT n, 'Customer ' || n, 'customer' || n || '@example.com', 'pbkdf2$' || lpad(n::text, 32, '0'),
       (ARRAY['BR', 'PT', 'US', 'DE'])[n % 4 + 1], timestamptz '2025-01-01' + (n % 365) * interval '1 day'
FROM generate_series(1, 5000) AS n;

INSERT INTO products
SELECT n, 'SKU-' || lpad(n::text, 4, '0'), 'Product ' || n, (n % 20) * 5 + 9.9
FROM generate_series(1, 50) AS n;

INSERT INTO orders
SELECT n, (n % 5000) + 1,
       (ARRAY['pending', 'paid', 'shipped', 'delivered', 'cancelled'])[n % 5 + 1],
       (n % 997) + 0.99, timestamptz '2025-01-01' + (n % 8760) * interval '1 hour'
FROM generate_series(1, 200000) AS n;

INSERT INTO order_items
SELECT o.id, (o.id % 50) + 1, (o.id % 3) + 1, p.price
FROM orders AS o
JOIN products AS p ON p.id = (o.id % 50) + 1;

ANALYZE;

-- An enum, to show that values of user-defined types come back as text.
CREATE TYPE delivery_speed AS ENUM ('standard', 'express');

-- A user function with the default volatility: the diagnostics server refuses to call it, because a
-- volatile function may have side effects. The quoted name shows that disguised names are caught too.
CREATE FUNCTION "touch order"(order_id integer) RETURNS integer
    LANGUAGE sql VOLATILE AS 'SELECT order_id';

-- A least-privilege login for the diagnostics server: it can read, nothing else.
CREATE ROLE diagnostics LOGIN PASSWORD 'diagnostics';
GRANT CONNECT ON DATABASE shop TO diagnostics;
GRANT USAGE ON SCHEMA public TO diagnostics;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO diagnostics;
ALTER ROLE diagnostics SET default_transaction_read_only = on;
