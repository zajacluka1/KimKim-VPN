# KimKim VPN MSIX artwork

These PNG assets contain the approved KimKim VPN shield-and-route mark.

| File | Dimensions | Purpose |
| --- | ---: | --- |
| `StoreLogo.png` | 100 × 100 | Store package logo |
| `Square150x150Logo.png` | 150 × 150 | Start menu / medium tile logo |
| `Square44x44Logo.png` | 44 × 44 | Small app logo |
| `Square300x300Logo.png` | 300 × 300 | High-resolution square artwork for future package surfaces |

`build/publish.ps1 -Msix` and `-Store` validate the PNG signature and exact dimensions, then copy these checked-in files into the MSIX layout. Packaging does not render icons or depend on GDI+.
