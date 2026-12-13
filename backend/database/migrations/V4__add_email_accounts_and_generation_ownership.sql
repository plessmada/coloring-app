CREATE TABLE coloring_app.accounts (
    id uuid PRIMARY KEY,
    email text NOT NULL,
    normalized_email text NOT NULL UNIQUE,
    created_at timestamptz NOT NULL
);

CREATE TABLE coloring_app.login_challenges (
    id uuid PRIMARY KEY,
    email text NOT NULL,
    normalized_email text NOT NULL UNIQUE,
    verifier bytea NOT NULL CHECK (octet_length(verifier) = 32),
    expires_at timestamptz NOT NULL,
    resend_at timestamptz NOT NULL CHECK (expires_at = resend_at + interval '9 minutes'),
    attempts integer NOT NULL CHECK (attempts BETWEEN 0 AND 5),
    state text NOT NULL CHECK (state IN ('Pending', 'Delivered', 'Failed', 'Consumed'))
);
CREATE INDEX login_challenges_expiry ON coloring_app.login_challenges (expires_at);

CREATE TABLE coloring_app.account_sessions (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES coloring_app.accounts (id) ON DELETE RESTRICT,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL CHECK (expires_at = created_at + interval '168 hours')
);
CREATE INDEX account_sessions_expiry ON coloring_app.account_sessions (expires_at);

ALTER TABLE coloring_app.generations
    ALTER COLUMN guest_session_id DROP NOT NULL,
    ADD CONSTRAINT generations_account_fk FOREIGN KEY (user_id)
        REFERENCES coloring_app.accounts (id) ON DELETE RESTRICT,
    ADD CONSTRAINT generations_one_owner CHECK (num_nonnulls(user_id, guest_session_id) = 1);

CREATE INDEX generations_account ON coloring_app.generations (user_id) WHERE user_id IS NOT NULL;
