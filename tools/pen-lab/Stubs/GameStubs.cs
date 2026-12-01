// Stand-ins for the game's cannon and world: only what the mod's shell code reads.
namespace Assets.Scripts.Craft.Parts
{
    public class PartData
    {
        public string Name = "";
    }
}

namespace Assets.Scripts.Craft.Parts.Modifiers.Weapons
{
    public class CannonData
    {
        public enum ProjectileStyle { Sphere, Slug }
        public enum ProjectileType { Basic, Explosive }

        private ProjectileType _projectileType = ProjectileType.Basic;

        public float CaliberInMilimeters = 75f;
        public ProjectileStyle AmmoStyle = ProjectileStyle.Slug;
        public float ProjectileVolume;        // the game's lead slug (only for a cannon without a tag)
        public float ProjectileVelocity = 750f;
        public float ProjectileLifetime = -1f;
        public Assets.Scripts.Craft.Parts.PartData Part = new Assets.Scripts.Craft.Parts.PartData();

        public ProjectileType AmmoType
        {
            get { return _projectileType; }
            set { _projectileType = value; }
        }
    }
}

namespace Assets.Scripts.Flight
{
    public class GameWorld
    {
        public static GameWorld Instance;
        public float? FloatingOriginSeaLevel;
    }
}

namespace Assets.Scripts
{
}
