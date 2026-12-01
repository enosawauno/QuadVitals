// Guards the guard: the fault counter and the boundary pattern the band relies on.
//
// The band's callbacks are written as function-try-blocks (see DeskBand.cpp). Nothing in a normal
// test run throws at them, so this probe builds the same pattern with the same compiler, throws out
// of it on purpose, and checks that the catch turns the throw into a returned value plus a counted
// fault. The counter rules are checked too, because the timer is only disarmed when the count
// reaches the limit and a clean tick resets it.
//
// Build + run: powershell -File scripts\probe-deskband-guard.ps1
#include <stdio.h>
#include <stdexcept>
#include "Guard.h"

static int g_fallbacks = 0;

// Same shape as the band's callbacks: function-try-block, catch-all, counted fault, fallback value.
static int Body(int mode) try
{
    if (mode == 1) throw std::runtime_error("boom");
    if (mode == 2) throw 42;
    return 7;
}
catch (...)
{
    pb::NoteFailure();
    ++g_fallbacks;
    return -1;
}

static void VoidBody(bool shouldThrow) try
{
    if (shouldThrow) throw std::runtime_error("paint");
}
catch (...)
{
    pb::NoteFailure();
    ++g_fallbacks;
}

int main()
{
    int checks = 0;
    int failures = 0;

    #define CHECK(what, condition) \
        do { ++checks; if (!(condition)) { printf("FAIL %s\n", what); ++failures; } } while (0)

    CHECK("starts clean", pb::FailureCount() == 0 && !pb::FailuresReached());

    CHECK("a clean call returns its value", Body(0) == 7);
    CHECK("a clean call does not count", pb::FailureCount() == 0);

    CHECK("a C++ exception is caught at the boundary", Body(1) == -1);
    CHECK("the fault is counted once", pb::FailureCount() == 1);
    CHECK("a non-std exception is caught too", Body(2) == -1);
    CHECK("the second fault is counted", pb::FailureCount() == 2);

    VoidBody(true);
    CHECK("a void boundary swallows without a return value", pb::FailureCount() == 3);

    while (pb::FailureCount() < pb::kFailureLimit) Body(1);
    CHECK("the limit is reached", pb::FailuresReached());

    Body(1);
    CHECK("the count stops at the limit", pb::FailureCount() == pb::kFailureLimit);
    CHECK("every throw reached the catch", g_fallbacks >= pb::kFailureLimit);

    pb::ClearFailures();
    CHECK("a clean tick clears the count", pb::FailureCount() == 0 && !pb::FailuresReached());

    #undef CHECK

    if (failures == 0) printf("guard probe passed (%d checks)\n", checks);
    return failures;
}
