// Fault counting for the shell's entry points.
//
// The band runs inside explorer.exe, so an exception that unwinds out of a callback is not ours
// to swallow somewhere else: it ends the shell. Every boundary the shell calls (the COM methods,
// the window procedure, the paint path, the settings loader) therefore ends in a catch-all that
// records the fault here and returns a failure value. One bad frame costs one repaint.
//
// The count is consecutive, not cumulative: a tick that finishes cleanly resets it. What must not
// happen is a state that throws on every tick, because the timer would turn it into a repaint loop
// inside a process we do not own. At kFailureLimit the band disarms its timer and keeps the last
// frame it managed to draw, until the shell or the dashboard asks for the band again.
#pragma once

namespace pb
{
    const int kFailureLimit = 8;

    inline int& FailureCount()
    {
        static int count = 0;
        return count;
    }

    inline void NoteFailure()
    {
        if (FailureCount() < kFailureLimit) ++FailureCount();
    }

    inline void ClearFailures()
    {
        FailureCount() = 0;
    }

    inline bool FailuresReached()
    {
        return FailureCount() >= kFailureLimit;
    }
}
