using System;
using System.Threading;

namespace DNF115CN.Game.Sessions;

public sealed class LogicalSession(string key)
{
	private readonly Lock _gate = new Lock();

	private SessionState _state;

	private long selectionRevision;

	/// <summary>Changes when authentication or character selection changes.</summary>
	public long SelectionRevision => Interlocked.Read(ref selectionRevision);

	public string Key { get; } = key;

	public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;

	public DateTimeOffset LastSeenAt { get; private set; } = DateTimeOffset.Now;

	public int AttachedConnections { get; private set; }

	public string? AccountName { get; private set; }

	public long? AccountId { get; private set; }

	public string? Token { get; private set; }

	public long? SelectedCharacterId { get; private set; }

	public SessionState State
	{
		get
		{
			using (_gate.EnterScope())
			{
				return _state;
			}
		}
	}

	public void Touch()
	{
		using (_gate.EnterScope())
		{
			LastSeenAt = DateTimeOffset.Now;
		}
	}

	public void Attach()
	{
		using (_gate.EnterScope())
		{
			AttachedConnections++;
			LastSeenAt = DateTimeOffset.Now;
		}
	}

	public void Detach()
	{
		using (_gate.EnterScope())
		{
			if (AttachedConnections > 0)
			{
				AttachedConnections--;
			}
			LastSeenAt = DateTimeOffset.Now;
		}
	}

	public void Authenticate(long accountId, string accountName, string token)
	{
		using (_gate.EnterScope())
		{
			AccountId = accountId;
			AccountName = accountName;
			Token = token;
			SelectedCharacterId = null;
			Interlocked.Increment(ref selectionRevision);
			if (_state < SessionState.Handshaken)
			{
				_state = SessionState.Handshaken;
			}
			_state = SessionState.Authenticated;
			LastSeenAt = DateTimeOffset.Now;
		}
	}

	public bool TryAdvance(SessionState to)
	{
		using (_gate.EnterScope())
		{
			if (to == _state)
			{
				return true;
			}
			if (!SessionStateMachine.CanTransition(_state, to))
			{
				return false;
			}
			_state = to;
			if (to == SessionState.RosterReady)
			{
				SelectedCharacterId = null;
			Interlocked.Increment(ref selectionRevision);
			}
			LastSeenAt = DateTimeOffset.Now;
			return true;
		}
	}

	public bool SelectCharacter(long characterId)
	{
		using (_gate.EnterScope())
		{
			if (_state != SessionState.RosterReady || !AccountId.HasValue || characterId <= 0)
			{
				return false;
			}
			SelectedCharacterId = characterId;
			Interlocked.Increment(ref selectionRevision);
			_state = SessionState.CharacterSelected;
			LastSeenAt = DateTimeOffset.Now;
			return true;
		}
	}

	public override string ToString()
	{
		return $"session({Key} state={State} account={AccountName ?? "-"} conns={AttachedConnections})";
	}
}
