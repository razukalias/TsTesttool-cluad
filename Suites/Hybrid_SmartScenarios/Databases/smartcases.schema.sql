-- Smart scenarios: case cards per scenario (kind), their sub cases, and the one-time tokens of the stamps form. Reset runs this file, then smartcases.seed.sql.
create table cases (id integer primary key autoincrement, kind text not null, title text not null, owner text not null, created text default current_timestamp);
create table subcases (id integer primary key autoincrement, parent_id integer not null references cases(id), title text not null, owner text not null);
create table tokens (token text primary key);