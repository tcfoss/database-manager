CREATE TYPE library_activity.closure_period AS RANGE
(
    SUBTYPE = date,
    MULTIRANGE_TYPE_NAME = library_activity.closure_periods
);
