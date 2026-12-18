CREATE TABLE library_activity.branch_closure_2026 PARTITION OF library_activity.branch_closure
    FOR VALUES FROM ('2026-01-01') TO ('2027-01-01');
