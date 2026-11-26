# Copilot Agent Instructions – Profile Generic Status Decoding

## Objective

Update DLMSTest to correctly interpret the Landis+Gyr E550 Series 2 Profile Generic data, especially the manufacturer-specific status register captured in Load Profile 1.

Use the Landis+Gyr E550 Series 2 Functional Description as the technical reference, particularly section 18, **Load Profiles**.

## 1. Confirmed meter configuration

The current meter exposes Load Profile 1:

- Profile Generic: `1.0.99.1.0.255`
- Capture period: 900 seconds (15 minutes)
- Capture objects: 6
- Entries in use: 22019
- Maximum entries: 22019
- Sort method: FIFO

Capture objects:

| Position | OBIS | Attribute | Description |
|---|---|---:|---|
| 1 | `0.0.1.0.0.255` | 2 | Clock |
| 2 | `0.0.96.240.12.255` | 18 | Manufacturer-specific status register |
| 3 | `1.1.1.8.0.255` | 2 | Active energy import |
| 4 | `1.1.2.8.0.255` | 2 | Active energy export |
| 5 | `1.1.3.8.0.255` | 2 | Reactive energy import |
| 6 | `1.1.4.8.0.255` | 2 | Reactive energy export |

The manufacturer-specific register is currently returned as a raw numeric value. We need to decode it.

## 2. Midnight entries – confirmed behaviour

Do not treat duplicate timestamps at midnight as an error.

Landis+Gyr documentation, section 18.3.7, pages 236–237, describes two possible midnight recording methods.

This meter uses the method where the first load profile entry is at midnight.

For a 15-minute profile this produces 97 entries per day:

| Timestamp | EOI (bit 23) | SOI (bit 19) | Meaning |
|---|---:|---:|---|
| 00:00 – first entry | 1 | 0 | End of previous day |
| 00:00 – second entry | 0 | 1 | Start of new day |
| 00:15 | 1 | 0 | Regular interval |

Both midnight entries contain the measured values of the last registration period of the previous day.

The meter output confirmed this behaviour:

| Timestamp | Manufacturer register | Hex |
|---|---:|---|
| 00:00 – first entry | 8388608 | `0x00800000` |
| 00:00 – second entry | 524288 | `0x00080000` |

These values correspond exactly to EOI and SOI respectively.

**Requirements:**
- Preserve both entries.
- Never deduplicate profile rows solely by timestamp.
- Do not interpret 97 entries as an abnormal result.
- Use the status register to distinguish the two midnight records.

## 3. Decode the manufacturer-specific register

The capture object is:

`0.0.96.240.12.255`

Attribute: `18`

Implement a decoder for this register as a 32-bit status word.

At minimum, implement and verify:

| Bit | Mask | Name | Meaning |
|---:|---:|---|---|
| 23 | `0x00800000` | EOI | End of interval – regular internal |
| 19 | `0x00080000` | SOI | Start of interval |

The decoder must also support the remaining status bits documented by Landis+Gyr.

Before implementing the complete mapping, inspect section 18.3 of the Functional Description, including its subsections and status-code tables.

Relevant topics include:
- Summer/winter time changes
- Power down and voltage failure/return
- Setting or adjusting the clock
- Rate switching
- Resetting
- Midnight timestamp
- Other irregular load-profile events

Do not invent bit meanings. Only implement mappings supported by the documentation.

Keep the bit numbering and hexadecimal masks explicit in the implementation.

## 4. Decoder output

For every profile row, retain the raw register value and expose decoded information.

Suggested output:

- Raw decimal value
- Raw hexadecimal value
- Set bit numbers
- Named status flags
- Human-readable classification

Example:

```text
Timestamp:       2026-11-26 00:00
Manufacturer:    8388608 (0x00800000)
EOI:             true
SOI:             false
Classification:  End of interval
```

Second midnight entry:

```text
Timestamp:       2026-11-26 00:00
Manufacturer:    524288 (0x00080000)
EOI:             false
SOI:             true
Classification:  Start of interval
```

The raw value must always remain available, even when no known bits are set.

Unknown or reserved bits must not be silently discarded.

## 5. Profile interpretation

Use the decoded status flags to improve the profile output.

In particular:
- Identify regular interval entries.
- Identify end-of-interval entries.
- Identify start-of-interval entries.
- Identify irregular entries where documented status flags indicate an event.
- Preserve the original row order returned by the meter.

Do not infer a new timestamp or change the timestamp based on EOI/SOI.

## 6. Preserve existing clock and range functionality

The clock-object work has already been tested successfully.

Keep the existing implementation that:
- Reads Clock object `0.0.1.0.0.255`.
- Reads clock attributes 2, 3 and 4.
- Uses the meter's timezone/deviation information.
- Checks clock status before proceeding.
- Uses the meter clock as the reference for the 24-hour range request.
- Does not fabricate timezone offsets for profile timestamps that omit deviation information.
- Reports the fixed-offset/DST limitation where appropriate.

Do not refactor or change this functionality as part of the status decoder implementation.

The existing range read returned 97 rows, which is correct for this meter's midnight recording method.

## 7. Tests

Add tests for the status decoder.

At minimum:

1. `8388608` decodes to EOI set and SOI clear.
2. `524288` decodes to SOI set and EOI clear.
3. `0x00880000` decodes both EOI and SOI as set.
4. Zero produces no set status flags.
5. Unknown bits remain visible in the raw value and set-bit output.
6. Two rows with identical timestamps are retained as separate rows.
7. The decoder handles the full supported 32-bit status word.

Use unit tests and avoid requiring a live meter connection.

## 8. Constraints

- Do not write to the meter.
- Do not change meter configuration.
- Do not clear or reset profile data.
- Do not change authentication, addressing or connection settings.
- Do not change the working clock or range-selection implementation.
- Do not deduplicate profile entries.
- Do not apply energy scalers to the manufacturer status register.
- Do not assume every bit has a known meaning.
- Avoid unrelated refactoring.

## 9. Completion criteria

When finished:

1. Build the solution.
2. Run all tests.
3. Verify the two midnight examples above.
4. Verify the full documented status-bit mapping.
5. Summarize the files changed.
6. Explain any status bits that could not be mapped from the available documentation.

Keep the implementation maintainable so that additional manufacturer-specific status bits can be added later.
