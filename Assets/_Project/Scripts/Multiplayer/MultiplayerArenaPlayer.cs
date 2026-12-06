using FishNet.Object;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Spellmite
{
    public sealed class MultiplayerArenaPlayer : NetworkBehaviour
    {
        [SerializeField, Min(0f)] private float moveSpeed = 5f;
        [SerializeField] private Vector2 arenaHalfSize = new Vector2(7f, 4f);

        private InputAction moveAction;

        public override void OnStartClient()
        {
            if (!IsOwner)
                return;

            moveAction = InputSystem.actions.FindAction("Player/Move", true);
            moveAction.Enable();
        }

        private void Update()
        {
            if (!IsOwner || moveAction == null || !Application.isFocused)
                return;

            Vector2 input = Vector2.ClampMagnitude(moveAction.ReadValue<Vector2>(), 1f);
            if (input == Vector2.zero)
                return;

            Vector3 position = transform.position;
            float distance = moveSpeed * Time.deltaTime;
            position.x = Mathf.Clamp(position.x + input.x * distance, -arenaHalfSize.x, arenaHalfSize.x);
            position.z = Mathf.Clamp(position.z + input.y * distance, -arenaHalfSize.y, arenaHalfSize.y);
            transform.position = position;
        }
    }
}
