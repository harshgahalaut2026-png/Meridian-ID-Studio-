# Field filters

Write them inside text objects: `{{Field|filter}}`. Filters chain left to right.

| Filter | Result |
|---|---|
| `upper`, `lower`, `title`, `trim` | Change case or trim |
| `default:General` | Used when the value is blank |
| `date:dd MMM yyyy` | Formats ISO dates only |
| `number:0.00`, `pad:6` | Number format, zero padding |
| `prefix:ID-`, `suffix: yrs` | Added only when the value is not blank |
| `if:S=STAFF` | Replaces a value equal to `S` (ignoring case) with `STAFF` |

Use quotes to keep a trailing space: `{{Name|prefix:"Dr. "}}`.
Combine fields by writing several tokens: `{{First}} {{Last}}`.
`|`, `{` and `}` cannot be used inside an argument.
