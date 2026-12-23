-- Typed product-body payload (JSON) and its diagnostics; catalog gets the body parser id.
ALTER TABLE documents ADD COLUMN payload jsonb;
ALTER TABLE documents ADD COLUMN payload_diagnostics text[] NOT NULL DEFAULT '{}';
ALTER TABLE product_formats ADD COLUMN body_parser_id text;
