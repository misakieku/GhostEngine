using Ghost.Engine;
using Ghost.Engine.Physics;
using Ghost.Entities;
using SDL;

namespace TestGame.Scenes;

internal interface ITestScene : IDisposable
{
    int EntityCapacity { get; }
    PhysicsConfig? PhysicsConfig => null;

    void Setup(EngineCore engine, World world);

    void OnKeyDown(EngineCore engine, World world, SDL_Keycode key)
    {
    }
}
