# LO-24 synthetic pilot dataset

This is a prepared, date-anchored QA scenario, not real warehouse data. Every entity uses the `SYN-` prefix. The file `scenario.json` is the canonical dataset, including two simulated warehouses, role aliases without credentials, products/lots, opening balances, a five-day transaction plan, and expected reconciliations.

**State:** `PLANNED_NOT_RUN`; **pilot days completed:** 0/5. Do not represent these records as an approved operational scope or import them into a demo/production catalog. The scenario's FEFO/expiry rules are candidate rules for exercising QA only; PO approval is still required for any live pilot.

The scenario start/expiry dates are anchored to 2026-12-02 to keep QA assertions reproducible. Shift the dates to the approved pilot start and obtain policy approval before any real-world use. Participant codes are role placeholders; they are not application logins and have no passwords. Final expected balances assume the planned one-unit count adjustment is approved; until then, the discrepancy remains open.

The project does not currently provide an approved loader that converts this package into tracked stock in a live database. Use this as the test script/data reference, and create records through the existing receiving/count/transfer workflows only in a dedicated QA environment. Do not seed lot balances with direct table edits.
