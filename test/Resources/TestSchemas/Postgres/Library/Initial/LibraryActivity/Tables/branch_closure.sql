CREATE TABLE library_activity.branch_closure
(
    branch_name text NOT NULL,
    closure_date date NOT NULL,
    closed_during library_activity.closure_period NOT NULL,
    reason text,
    PRIMARY KEY (branch_name, closure_date)
)
PARTITION BY RANGE (closure_date);
