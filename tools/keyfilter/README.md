# The click removal network

`KeyFilter.cs` runs a small network (206,000 weights) that tells keypresses from a voice. These scripts make its
weights; the app doesn't need them.

- `pool.py` prepares the sounds: speech and noises from Microsoft's MS-SNSD, recorded key sounds, and typing recorded
  through a real microphone, with random ringing, rooms, speeds and levels.
- `train.py 20 net.pt` trains for 20 minutes on a CPU (PyTorch). Speech + keypresses + background noise go in, and it
  learns the gain in each band that gives back the speech and the background.
- `export.py net.pt ../../KeyFilterWeights.cs ../../linux/Core/KeyFilterWeights.cs` writes the weights as C#.

The recordings aren't in the repository: typing can be read back from its sound, so never commit one.
