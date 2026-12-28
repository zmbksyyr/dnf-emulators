#ifndef ENCODING_TRACE_BUDGET_H
#define ENCODING_TRACE_BUDGET_H
/* Per-origin budgets: a rendering loop cannot spend a packet writer's quota.
 * Caller holds a lock. Keys are the native converter and its direct caller. */
typedef struct {
    ULONG_PTR converter, origin;
    unsigned count;
} EncodingTraceOrigin;
typedef struct { EncodingTraceOrigin origins[64]; } EncodingTraceBudget;

static int encoding_trace_admit(EncodingTraceBudget *budget, ULONG_PTR converter,
                                ULONG_PTR origin) {
    if (!converter || !origin) return 0;
    for (unsigned i = 0; i < 64; ++i) {
        EncodingTraceOrigin *slot = &budget->origins[i];
        if (!slot->count) {
            slot->converter = converter;
            slot->origin = origin;
            slot->count = 1;
            return 1;
        }
        if (slot->converter == converter && slot->origin == origin) {
            if (slot->count >= 2) return 0;
            ++slot->count;
            return 1;
        }
    }
    return 0;
}
#endif
