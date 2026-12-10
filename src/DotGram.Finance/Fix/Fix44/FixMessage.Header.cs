using System.Collections.Generic;

namespace DotGram.Finance.Fix.Fix44;

// Written by generate.cs from the FIX 4.4 repository; not edited by hand.
// Derived from the FIX Protocol specification (FIX Unified Repository, 2010 edition), Copyright FIX Protocol Limited, https://www.fixtrading.org.

public abstract partial class FixMessage
{
	/// <summary>
	/// Takes a field of the standard header or trailer, and answers whether the tag was one of
	/// theirs, so that a message type's own constructor can report what neither it nor this took.
	/// </summary>
	/// <param name="field">The field to take.</param>
	private protected bool SetStandardField(FixField field)
	{
		switch (field.Tag)
		{
			case FixTag.BeginString: Hold0(1UL << 0, (FixField.Text)field); break;
			case FixTag.BodyLength: Hold0(1UL << 1, (FixField.Integer)field); break;
			case FixTag.MsgType: Hold0(1UL << 2, (FixField.Text)field); break;
			case FixTag.SenderCompID: Hold0(1UL << 3, (FixField.Text)field); break;
			case FixTag.TargetCompID: Hold0(1UL << 4, (FixField.Text)field); break;
			case FixTag.OnBehalfOfCompID: Hold0(1UL << 5, (FixField.Text)field); break;
			case FixTag.DeliverToCompID: Hold0(1UL << 6, (FixField.Text)field); break;
			case FixTag.SecureDataLen: Hold0(1UL << 7, (FixField.Integer)field); break;
			case FixTag.SecureData: Hold0(1UL << 8, (FixField.Data)field); break;
			case FixTag.MsgSeqNum: Hold0(1UL << 9, (FixField.Integer)field); break;
			case FixTag.SenderSubID: Hold0(1UL << 10, (FixField.Text)field); break;
			case FixTag.SenderLocationID: Hold0(1UL << 11, (FixField.Text)field); break;
			case FixTag.TargetSubID: Hold0(1UL << 12, (FixField.Text)field); break;
			case FixTag.TargetLocationID: Hold0(1UL << 13, (FixField.Text)field); break;
			case FixTag.OnBehalfOfSubID: Hold0(1UL << 14, (FixField.Text)field); break;
			case FixTag.OnBehalfOfLocationID: Hold0(1UL << 15, (FixField.Text)field); break;
			case FixTag.DeliverToSubID: Hold0(1UL << 16, (FixField.Text)field); break;
			case FixTag.DeliverToLocationID: Hold0(1UL << 17, (FixField.Text)field); break;
			case FixTag.PossDupFlag: Hold0(1UL << 18, (FixField.Boolean)field); break;
			case FixTag.PossResend: Hold0(1UL << 19, (FixField.Boolean)field); break;
			case FixTag.SendingTime: Hold0(1UL << 20, (FixField.Timestamp)field); break;
			case FixTag.OrigSendingTime: Hold0(1UL << 21, (FixField.Timestamp)field); break;
			case FixTag.XmlDataLen: Hold0(1UL << 22, (FixField.Integer)field); break;
			case FixTag.XmlData: Hold0(1UL << 23, (FixField.Data)field); break;
			case FixTag.MessageEncoding: Hold0(1UL << 24, (FixField.Text)field); break;
			case FixTag.LastMsgSeqNumProcessed: Hold0(1UL << 25, (FixField.Integer)field); break;
			case FixTag.NoHops: Hold0(1UL << 26, (FixField.Integer)field); break;
			case FixTag.HopCompID:
				if (noHopsGroups is null && !Has0(1UL << 26)) Uncounted(FixTag.NoHops, field);
				(noHopsGroups ??= []).Add(new ((FixField.Text)field));
				break;
			case FixTag.HopSendingTime:
				if (None(noHopsGroups))
					Unentered(field);
				else if (noHopsGroups![^1]._hopSendingTime is not null)
					Duplicate(field, FixTag.NoHops, noHopsGroups!.Count - 1);
				else
					noHopsGroups![^1]._hopSendingTime = (FixField.Timestamp)field;
				break;
			case FixTag.HopRefID:
				if (None(noHopsGroups))
					Unentered(field);
				else if (noHopsGroups![^1]._hopRefID is not null)
					Duplicate(field, FixTag.NoHops, noHopsGroups!.Count - 1);
				else
					noHopsGroups![^1]._hopRefID = (FixField.Integer)field;
				break;
			case FixTag.SignatureLength: if (_signatureLength is not null) Duplicate(field); _signatureLength = (FixField.Integer)field; break;
			case FixTag.Signature: if (_signature is not null) Duplicate(field); _signature = (FixField.Data)field; break;
			case FixTag.CheckSum: if (_checkSum is not null) Duplicate(field); _checkSum = (FixField.Text)field; break;

			default: return false;
		}

		return true;
	}

	/// <summary>The FIX BeginString, tag 8, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? BeginString => (FixField.Text?)Held0(1UL << 0);

	/// <summary>The FIX BodyLength, tag 9, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Integer? BodyLength => (FixField.Integer?)Held0(1UL << 1);

	/// <summary>The FIX MsgType, tag 35, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? MsgType => (FixField.Text?)Held0(1UL << 2);

	/// <summary>The FIX SenderCompID, tag 49, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? SenderCompID => (FixField.Text?)Held0(1UL << 3);

	/// <summary>The FIX TargetCompID, tag 56, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? TargetCompID => (FixField.Text?)Held0(1UL << 4);

	/// <summary>The FIX OnBehalfOfCompID, tag 115, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? OnBehalfOfCompID => (FixField.Text?)Held0(1UL << 5);

	/// <summary>The FIX DeliverToCompID, tag 128, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? DeliverToCompID => (FixField.Text?)Held0(1UL << 6);

	/// <summary>The FIX SecureDataLen, tag 90, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Integer? SecureDataLen => (FixField.Integer?)Held0(1UL << 7);

	/// <summary>The FIX SecureData, tag 91, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Data? SecureData => (FixField.Data?)Held0(1UL << 8);

	/// <summary>The FIX MsgSeqNum, tag 34, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Integer? MsgSeqNum => (FixField.Integer?)Held0(1UL << 9);

	/// <summary>The FIX SenderSubID, tag 50, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? SenderSubID => (FixField.Text?)Held0(1UL << 10);

	/// <summary>The FIX SenderLocationID, tag 142, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? SenderLocationID => (FixField.Text?)Held0(1UL << 11);

	/// <summary>The FIX TargetSubID, tag 57, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? TargetSubID => (FixField.Text?)Held0(1UL << 12);

	/// <summary>The FIX TargetLocationID, tag 143, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? TargetLocationID => (FixField.Text?)Held0(1UL << 13);

	/// <summary>The FIX OnBehalfOfSubID, tag 116, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? OnBehalfOfSubID => (FixField.Text?)Held0(1UL << 14);

	/// <summary>The FIX OnBehalfOfLocationID, tag 144, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? OnBehalfOfLocationID => (FixField.Text?)Held0(1UL << 15);

	/// <summary>The FIX DeliverToSubID, tag 129, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? DeliverToSubID => (FixField.Text?)Held0(1UL << 16);

	/// <summary>The FIX DeliverToLocationID, tag 145, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? DeliverToLocationID => (FixField.Text?)Held0(1UL << 17);

	/// <summary>The FIX PossDupFlag, tag 43, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Boolean? PossDupFlag => (FixField.Boolean?)Held0(1UL << 18);

	/// <summary>The FIX PossResend, tag 97, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Boolean? PossResend => (FixField.Boolean?)Held0(1UL << 19);

	/// <summary>The FIX SendingTime, tag 52, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Timestamp? SendingTime => (FixField.Timestamp?)Held0(1UL << 20);

	/// <summary>The FIX OrigSendingTime, tag 122, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Timestamp? OrigSendingTime => (FixField.Timestamp?)Held0(1UL << 21);

	/// <summary>The FIX XmlDataLen, tag 212, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Integer? XmlDataLen => (FixField.Integer?)Held0(1UL << 22);

	/// <summary>The FIX XmlData, tag 213, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Data? XmlData => (FixField.Data?)Held0(1UL << 23);

	/// <summary>The FIX MessageEncoding, tag 347, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Text? MessageEncoding => (FixField.Text?)Held0(1UL << 24);

	/// <summary>The FIX LastMsgSeqNumProcessed, tag 369, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Integer? LastMsgSeqNumProcessed => (FixField.Integer?)Held0(1UL << 25);

	/// <summary>The FIX NoHops, tag 627, of this message's StandardHeader; null when the field is absent.</summary>
	public FixField.Integer? NoHops => (FixField.Integer?)Held0(1UL << 26);

	/// <summary>The entries counted by NoHops, tag 627; null when the group is absent.</summary>
	public List<FixMessage.NoHopsGroup>? NoHopsGroups => noHopsGroups;
	internal List<NoHopsGroup>? noHopsGroups;

	/// <summary>The FIX SignatureLength, tag 93, of this message's StandardTrailer; null when the field is absent.</summary>
	public FixField.Integer? SignatureLength => _signatureLength;
	internal FixField.Integer? _signatureLength;

	/// <summary>The FIX Signature, tag 89, of this message's StandardTrailer; null when the field is absent.</summary>
	public FixField.Data? Signature => _signature;
	internal FixField.Data? _signature;

	/// <summary>The FIX CheckSum, tag 10, of this message's StandardTrailer; null when the field is absent.</summary>
	public FixField.Text? CheckSum => _checkSum;
	internal FixField.Text? _checkSum;

	/// <summary>One entry of the group counted by NoHops, tag 627.</summary>
	public sealed class NoHopsGroup : IFixEntry
	{
		internal NoHopsGroup(FixField.Text delimiter)
		{
			HopCompID = delimiter;
		}

		/// <summary>The FIX HopCompID, tag 628, wire type <c>String</c>: the entry's delimiter, its first field, which every entry has.</summary>
		public FixField.Text HopCompID { get; }

		/// <summary>The FIX HopSendingTime, tag 629, wire type <c>UTCTimestamp</c>; null when the field is absent.</summary>
		public FixField.Timestamp? HopSendingTime => _hopSendingTime;
		internal FixField.Timestamp? _hopSendingTime;

		/// <summary>The FIX HopRefID, tag 630, wire type <c>SeqNum</c>; null when the field is absent.</summary>
		public FixField.Integer? HopRefID => _hopRefID;
		internal FixField.Integer? _hopRefID;

		FixField IFixEntry.Opener => HopCompID;

		bool IFixEntry.Has(int tag)
		{
			return tag is 628 or 629 or 630;
		}

		IFixEntry? IFixCarrier.Holder(int tag, int position, out FixGroupStep step)
		{
			step = default;

			return null;
		}
	}
}
