# Template-Rules

Your own C# rules and code fixes, written with [Scribe](https://github.com/BulletsForHumanity/Scribe).

| Project | What it is |
| --- | --- |
| `Template-Rules` | The library. `dotnet pack` makes a package that contains everything it needs |
| `Template-Rules.Tests` | Its tests. Run them with `dotnet test` |
| `Template-Rules.Sample` | An app that uses the library, and breaks a rule on purpose |

Build it, and the sample reports `TMPL002`. Open it in your editor, and the lightbulb repairs the code.

The attribute `[Key]` is written into every project that uses the library. If one of them shows its internals to another, through `InternalsVisibleTo`, the second gets the warning `CS0436`. Put the attribute into a small package of its own then.

Then change a rule and build again. To add another shape with a test, run this here:

```bash
dotnet new scribe-shape -n Order --rules Template-Rules
```

To try the library in another repository without publishing it, see [Local development](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/project-setup.md#local-development-localdev).

What rules can say is in [The Shape DSL](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/dsl.md).
