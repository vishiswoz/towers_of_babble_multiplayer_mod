// Minimal stand-ins to test the real GuestRack state swaps without a Unity process.
using System;
using System.Collections.Generic;
using SticksAndStones.Build;

namespace SticksAndStones.Build
{
    internal sealed class Rack(int capacity)
    {
        public int Capacity { get; private set; } = capacity;
        public List<char> Tiles { get; } = new();
        public int Count => Tiles.Count;
        public bool IsFull => Count == Capacity;
        public void Grow(int n) => Capacity += n;
        public void Clear() => Tiles.Clear();
        public bool TryAdd(char c)
        {
            if (IsFull) return false;
            Tiles.Add(c);
            return true;
        }
    }
}

namespace SticksAndStones.Game
{
    internal sealed class GameController
    {
        Rack _rack = new(6);
        Random _rng = new(42);
        int _cleverRefillsThisTurn = 1;
        readonly List<char> _staging = new();
        readonly List<int> _stagingSlots = new();
        public bool PlacingOrMoving, Reject, Throw;
        public int InventoryCount, Clears;
        public bool HostStateOk => _cleverRefillsThisTurn == 1 && _rng == Original;
        public readonly Random Original;
        public GameController()
        {
            Original = _rng;
            _rack.Tiles.AddRange("DOCTOR");
        }
        public int RackCapacity => _rack.Capacity;
        public IReadOnlyList<char> StagedLetters => _staging;
        public IReadOnlyList<char> RackTiles => _rack.Tiles;
        public void Grow() => _rack.Grow(2);
        char DrawTile(Random random) => (char)('A' + random.Next(26));
        void EnsureRequiredLetter() {}
        bool UiInputBlocked => false;
        public void UIStageLetter(char c)
        {
            _stagingSlots.Add(_rack.Tiles.IndexOf(c));
            if (_rack.Tiles.Remove(c)) _staging.Add(c);
        }
        public void UISubmitWord()
        {
            if (Throw) throw new InvalidOperationException();
            if (Reject) return;
            if (!SharedKingdom.GuestRack.Submitting) throw new Exception("Would take over cursor");
            InventoryCount++;
            _staging.Clear();
            _stagingSlots.Clear();
            if (_rack.Count == 0) Clears++;
        }
    }
}
