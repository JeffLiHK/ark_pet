# Model Priestess as a standalone offline PRTS Terminal

We are adding Priestess as a Meta narrative element that interacts directly with the user (Oracle / Doctor). Rather than implementing her as a standard `CharacterPack` in `PetWindow`, integrating an LLM, or inspecting external OS foreground windows, we model her as a standalone, non-activating `PRTS 終端` overlay driven by offline JSON dialogue scripts and ArkPet-internal context (active pets, notifications, and local time). This keeps desktop features 100% offline-capable, avoids external asset dependencies or privacy/antivirus concerns, and matches her lore role as a system-level presence behind PRTS.

## Considered Options

- **Standard `CharacterPack` / `PetWindow`**: Rejected because Priestess has no official Spine chibi animations, and occupying a pet slot undermines the "system-level Meta observer" framing.
- **LLM-powered free chat**: Rejected because ArkPet desktop features must work offline without user-supplied API keys, and scripted branches preserve exact tone and progression.
- **OS foreground-window awareness**: Rejected to avoid privacy concerns and false-positive antivirus flags.
