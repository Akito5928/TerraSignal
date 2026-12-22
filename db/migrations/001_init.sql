-- TerraSignal schema v1 (DATA_MODEL.md). External codes are attributes, never primary keys.
-- Raw bytes live in object/file storage; this database stores identity, observations, parse results and series state.

CREATE TABLE raw_documents (
    sha256          char(64)    PRIMARY KEY,
    byte_length     bigint      NOT NULL CHECK (byte_length >= 0),
    first_seen_utc  timestamptz NOT NULL,
    first_url       text        NOT NULL,
    first_feed      text        NOT NULL
);

CREATE TABLE document_observations (
    id               bigserial   PRIMARY KEY,
    sha256           char(64)    NOT NULL REFERENCES raw_documents(sha256),
    observed_at_utc  timestamptz NOT NULL,
    feed             text        NOT NULL,
    entry_id         text        NOT NULL DEFAULT '',
    url              text        NOT NULL,
    http_status      int         NOT NULL,
    content_type     text,
    content_encoding text
);
CREATE INDEX ix_observations_sha ON document_observations (sha256);
CREATE INDEX ix_observations_url ON document_observations (url);

CREATE TABLE documents (
    sha256               char(64)    PRIMARY KEY REFERENCES raw_documents(sha256),
    parse_status         text        NOT NULL,   -- Success | ParseFailed | ResourceLimitExceeded
    route_outcome        text        NOT NULL,   -- Matched | UnsupportedProduct | AwaitingCatalogMapping | FormatNotEnabled | Ambiguous | NotRouted
    format_id            text,
    control_status       text,                   -- 通常 / 訓練 / 試験 / unknown value verbatim
    control_title        text,
    info_kind            text,
    info_kind_version    text,
    info_type_source     text,
    serial_text          text,                   -- never an integer
    event_ids            text[]      NOT NULL DEFAULT '{}',
    editorial_office     text,
    control_datetime_raw text,
    control_datetime_utc timestamptz,
    report_datetime_raw  text,
    report_datetime_utc  timestamptz,
    header               jsonb,                  -- complete verbatim header (all time fields with precision)
    series_id            text,
    series_confidence    text,
    series_state         text,
    ingest_flags         int         NOT NULL DEFAULT 0,
    live_eligible        boolean     NOT NULL DEFAULT false,
    may_notify           boolean     NOT NULL DEFAULT false,
    parse_error          text,
    first_seen_utc       timestamptz NOT NULL,
    arrival_seq          bigserial   NOT NULL UNIQUE
);
CREATE INDEX ix_documents_seen   ON documents (first_seen_utc DESC, sha256);
CREATE INDEX ix_documents_status ON documents (control_status);
CREATE INDEX ix_documents_title  ON documents (control_title);
CREATE INDEX ix_documents_series ON documents (series_id);
CREATE INDEX ix_documents_events ON documents USING gin (event_ids);

CREATE TABLE product_formats (
    id                 text    PRIMARY KEY,
    title              text    NOT NULL,           -- byte-exact Control/Title
    info_kind          text    NOT NULL,
    info_kind_version  text    NOT NULL,
    body_namespace     text,
    data_type_code     text,                       -- metadata only, may be a pattern; never a routing key
    series_rule_id     text    NOT NULL DEFAULT 'generic-provisional',
    lifecycle          text    NOT NULL DEFAULT 'Unclassified',
    enabled            boolean NOT NULL DEFAULT false
);
CREATE UNIQUE INDEX ux_product_formats_key ON product_formats (title, info_kind, info_kind_version, coalesce(body_namespace, ''));

CREATE TABLE product_format_aliases (
    variant_title    text PRIMARY KEY,
    canonical_title  text NOT NULL,
    evidence         text NOT NULL
);

CREATE TABLE poll_state (
    feed                  text        PRIMARY KEY,
    etag                  text,
    last_modified         text,
    last_attempt_utc      timestamptz,
    last_success_utc      timestamptz,
    last_status           int,
    consecutive_failures  int         NOT NULL DEFAULT 0,
    last_error            text
);

-- ONE counter per UTC day for the whole source IP (rows per host only for diagnostics). JMA blocks per IP at 10 GB/day.
CREATE TABLE download_budget (
    day    date   NOT NULL,
    host   text   NOT NULL,
    bytes  bigint NOT NULL DEFAULT 0,
    PRIMARY KEY (day, host)
);

CREATE TABLE kill_switch (
    name        text        PRIMARY KEY,           -- 'ingest' | 'public-display' | 'format:<id>'
    enabled     boolean     NOT NULL DEFAULT false,
    reason      text,
    updated_utc timestamptz NOT NULL DEFAULT now()
);
INSERT INTO kill_switch (name) VALUES ('ingest'), ('public-display');

CREATE TABLE audit_log (
    id          bigserial   PRIMARY KEY,
    at_utc      timestamptz NOT NULL DEFAULT now(),
    actor       text        NOT NULL,
    action      text        NOT NULL,
    detail      jsonb
);
