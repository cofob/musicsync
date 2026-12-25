# HLSL to GLSL translator of the projectM mode

`hlslparser` of Unknown Worlds Entertainment and Thekla, Inc., in the version that projectM 4.1.8 ships in `vendor/hlslparser`. The license is MIT (`LICENSE`). The mode `projectM` needs exactly this version, because its text decides how the shaders round.

Changes against projectM's copy:

- `Engine.cpp` works without iostream and locale, and keeps the messages in memory.
- `Engine.h` calls `abort` in place of a C++ exception.
- `Translate.cpp` compiles all files as one unit and has the only function that the renderer calls (`Translate.hpp`). Each program with `GLES.hpp` must link it.

Do not reformat the files, so that a new version of projectM stays easy to compare.
