using UnityEngine;

namespace Bunker
{
    /// The materials and sounds the bunker is built from. Made by the build script (BunkerKitBuilder) and
    /// kept in the Bunker scene, because a maze made while the game runs can't create materials safely
    /// (shaders the build doesn't know about would come out pink).
    public class BunkerKit : MonoBehaviour
    {
        public Material floor, ceiling, wall, wallBand, steel, hazard, rust, crate, barrel, locker, barrier, stairs;
        public Material water, gas, keyGlow, exitGlow, redLamp, whiteLamp, lampHousing, pipe, medkit, wire, crack, sign;
        public Material bloodPool, dust;
    }
}
