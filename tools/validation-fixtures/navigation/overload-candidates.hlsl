// NAV-0003: inspect Definition on each helper call below.
// Current behavior returns BOTH written helper declarations for either call.
// This file is standalone; no commercial source or Unity dependency.
float helper(float x) { return x; }
float helper(float x, float y) { return x + y; }

float oneArgument()
{
    return helper(1.0);
}

float twoArguments()
{
    return helper(1.0, 2.0);
}
