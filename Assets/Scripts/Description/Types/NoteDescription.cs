using UnityEngine;

namespace DLS.Description
{
	public class NoteDescription
	{
		public string Text;
		public Vector2 Position;

		public NoteDescription Clone() => new() { Text = Text, Position = Position };
	}
}
