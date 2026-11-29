# Pirate Locomotion

Updated and expanded VR locomotion system based off Another Axiom's open source Gorilla Locomotion.

**SUPPORTED UNITY VERSIONS ARE 2019.3-7000** *as of November 29th 2026*

Features:

* Material based hit sounds scaled by impact speed
* Impact scaled vibrations
* Snap and smooth turning on the right thumbstick
* Momentum preserving sliding on slippery surfaces
* Automatic physics refresh rate syncing
* Player scale support

Fixes:

* Updated old XRRig with XROrigin on Floor tracking with a CameraOffset child
* Updated materials to URP based ones
* Named the hand followers to their controller counterparts
* Fixed the followers not following the controllers' rotation
* Fixed the default scene being overriden by reimporting the locomotion package
* Fixed feeling glued to the floor by removing downward hand suction and adding a frictionless collider material
* Fixed sloppy launches by running locomotion in FixedUpdate with time based velocity averaging and peak retention
* Fixed two hand running cutting pushes in half
* Fixed the body capsule swinging when tilting your head
* Fixed mesh hit sound lag spikes and Unity 6000+ warnings

