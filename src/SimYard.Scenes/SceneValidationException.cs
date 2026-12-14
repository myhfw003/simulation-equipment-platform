namespace SimYard.Scenes;

/// <summary>模板不满足可运行场景的约束；消息可直接显示给模板作者。</summary>
public sealed class SceneValidationException(string message) : ArgumentException(message)
{
}
