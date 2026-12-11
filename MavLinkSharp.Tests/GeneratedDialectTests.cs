using MavLinkSharp.Generated;

namespace MavLinkSharp.Tests
{
    public class GeneratedDialectTests
    {
        [Fact]
        public void Common_MetadataParity_MatchesRuntimeXml()
        {
            var runtime = new MavLinkContext();
            runtime.Initialize("common.xml");

            var generated = CommonDialect.CreateContext();

            Assert.Equal(runtime.Metadata.MessagesDictionary.Count, generated.Metadata.MessagesDictionary.Count);

            foreach (var kv in runtime.Metadata.MessagesDictionary.OrderBy(x => x.Key))
            {
                var r = kv.Value;
                Assert.True(generated.Metadata.MessagesDictionary.TryGetValue(kv.Key, out var g), $"Missing generated message {kv.Key} ({r.Name})");

                Assert.Equal(r.Name, g.Name);
                Assert.Equal(r.CrcExtra, g.CrcExtra);
                Assert.Equal(r.PayloadLength, g.PayloadLength);
                Assert.Equal(r.MaxPayloadLength, g.MaxPayloadLength);
                Assert.Equal(r.OrderedFields.Count, g.OrderedFields.Count);

                for (int i = 0; i < r.OrderedFields.Count; i++)
                {
                    var rf = r.OrderedFields[i];
                    var gf = g.OrderedFields[i];
                    Assert.Equal(rf.Name, gf.Name);
                    Assert.Equal(rf.Type, gf.Type);
                    Assert.Equal(rf.Enum, gf.Enum);
                    Assert.Equal(rf.Extended, gf.Extended);
                    Assert.Equal(rf.Ordinal, gf.Ordinal);
                    Assert.Equal(rf.Length, gf.Length);
                    Assert.Equal(rf.Offset, gf.Offset);
                    Assert.Equal(rf.ArrayLength, gf.ArrayLength);
                }
            }

            Assert.True(generated.Metadata.EnumsDictionary.ContainsKey("MAV_STATE"));
            Assert.True(generated.Metadata.CommandsDictionary.Count > 0);
        }

        [Fact]
        public void Heartbeat_RoundTrip_MatchesRuntimeFrame()
        {
            var runtime = new MavLinkContext();
            runtime.Initialize("common.xml");

            var msg = runtime.Metadata.MessagesDictionary.Values.First(m => m.Name == "HEARTBEAT");
            var frame = new Frame { Context = runtime, StartMarker = Protocol.V2.StartMarker, SystemId = 1, ComponentId = 2, PacketSequence = 3, Message = msg, MessageId = msg.Id };
            frame.SetFields(new Dictionary<string, object>
            {
                ["type"] = (byte)6,
                ["autopilot"] = (byte)8,
                ["base_mode"] = (byte)81,
                ["custom_mode"] = 12345u,
                ["system_status"] = (byte)4,
                ["mavlink_version"] = (byte)3,
            });

            var gen = new Heartbeat
            {
                Type = 6,
                Autopilot = 8,
                BaseMode = 81,
                CustomMode = 12345u,
                SystemStatus = 4,
                MavlinkVersion = 3,
            };
            var genFrame = gen.ToFrame(systemId: 1, componentId: 2, sequence: 3);

            Assert.Equal(frame.PayloadLength, genFrame.PayloadLength);
            Assert.Equal(frame.Message.CrcExtra, genFrame.Message.CrcExtra);
            Assert.Equal(frame.Payload.Take(frame.PayloadLength), genFrame.Payload.Take(genFrame.PayloadLength));

            var roundTrip = Heartbeat.Read(genFrame.Payload.AsSpan(0, genFrame.PayloadLength));
            Assert.Equal(gen.Type, roundTrip.Type);
            Assert.Equal(gen.Autopilot, roundTrip.Autopilot);
            Assert.Equal(gen.BaseMode, roundTrip.BaseMode);
            Assert.Equal(gen.CustomMode, roundTrip.CustomMode);
            Assert.Equal(gen.SystemStatus, roundTrip.SystemStatus);
            Assert.Equal(gen.MavlinkVersion, roundTrip.MavlinkVersion);
        }

        [Fact]
        public void SysStatus_ExtensionFields_RoundTrip()
        {
            var msg = new SysStatus
            {
                OnboardControlSensorsPresent = 1,
                OnboardControlSensorsEnabled = 2,
                OnboardControlSensorsHealth = 3,
                Load = 10,
                VoltageBattery = 11000,
                CurrentBattery = -1,
                BatteryRemaining = 75,
            };

            var payload = new byte[SysStatus.MaxPayloadLength];
            var written = msg.Write(payload);
            Assert.Equal(SysStatus.PayloadLength, written);

            var read = SysStatus.Read(payload);
            Assert.Equal(msg.Load, read.Load);
            Assert.Equal(msg.VoltageBattery, read.VoltageBattery);
            Assert.Equal(msg.CurrentBattery, read.CurrentBattery);
            Assert.Equal(msg.BatteryRemaining, read.BatteryRemaining);
            Assert.Equal((ushort)0, read.DropRateComm);
        }

        [Fact]
        public void Statustext_CharArray_RoundTrip()
        {
            var msg = new Statustext
            {
                Severity = 2,
                Text = "hello".ToCharArray(),
            };

            var payload = new byte[Statustext.MaxPayloadLength];
            msg.Write(payload);
            var read = Statustext.Read(payload);

            Assert.Equal((byte)2, read.Severity);
            Assert.Equal('h', read.Text[0]);
            Assert.Equal('e', read.Text[1]);
            Assert.Equal('o', read.Text[4]);
        }

        [Fact]
        public void TryRead_MismatchedMessageId_ReturnsFalse()
        {
            var frame = new Heartbeat().ToFrame();
            Assert.False(SysStatus.TryRead(frame, out var value));
            Assert.Null(value);
        }
    }
}


