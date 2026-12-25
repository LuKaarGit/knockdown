// The part of BRUTAL's Jolt wrapper that Knockdown uses, for the browser. BRUTAL ships its native libraries for Windows, Linux
// and macOS only; these functions carry the same names and layouts, so its C# side and the game run on them unchanged.
#include <Jolt/Jolt.h>
#include <Jolt/RegisterTypes.h>
#include <Jolt/Core/Factory.h>
#include <Jolt/Core/TempAllocator.h>
#include <Jolt/Core/JobSystemSingleThreaded.h>
#include <Jolt/Core/JobSystemThreadPool.h>
#include <Jolt/Physics/PhysicsSettings.h>
#include <Jolt/Physics/PhysicsSystem.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Body/BodyLock.h>
#include <Jolt/Physics/Body/BodyFilter.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/ContactListener.h>
#include <Jolt/Physics/Collision/PhysicsMaterial.h>
#include <Jolt/Physics/Collision/BroadPhase/BroadPhaseLayerInterfaceTable.h>
#include <Jolt/Physics/Collision/BroadPhase/ObjectVsBroadPhaseLayerFilterTable.h>
#include <Jolt/Physics/Collision/ObjectLayerPairFilterTable.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>
#include <Jolt/Physics/Collision/Shape/RotatedTranslatedShape.h>
#include <Jolt/Physics/Character/CharacterVirtual.h>
#include <Jolt/Physics/Vehicle/VehicleConstraint.h>
#include <Jolt/Physics/Vehicle/WheeledVehicleController.h>
#include <atomic>
#include <cstring>
#include <string>
#include <vector>
using namespace JPH;

struct f3 { float x, y, z; }; struct f4 { float x, y, z, w; }; struct f44 { f4 c[4]; };
static inline Vec3 V(f3 v) { return Vec3(v.x, v.y, v.z); }
static inline Quat Q(f4 q) { return Quat(q.x, q.y, q.z, q.w); }
static inline f3 F(Vec3 v) { return { v.GetX(), v.GetY(), v.GetZ() }; }
static std::string sError;
#define API extern "C" __attribute__((used))

struct BodyStateC { f3 pos; uint32 flags; f4 rot; f3 lin; f3 ang; uint64 user; };
struct EventC { uint32 kind, body1, body2, sub1, sub2; float depth; f3 normal, point; uint64 user1, user2; };
struct RayC { f3 origin; float p0; f3 dir; float p1; };
struct HitC { uint32 body; float fraction; uint32 sub; };
struct StepC { f3 down; float p0; f3 up; float p1; float minForward, forwardTest, cosForward, p2; f3 extra; float p3; };
struct DiffC { int left, right; float ratio, split, slip, torque; };
static_assert(sizeof(BodyStateC) == 64 && sizeof(EventC) == 64 && sizeof(RayC) == 32 && sizeof(HitC) == 12 && sizeof(StepC) == 64 && sizeof(PhysicsSettings) == 88 && sizeof(DiffC) == sizeof(VehicleDifferentialSettings));

API uint32 Body_GetID(Body *b) { return b->GetID().GetIndexAndSequenceNumber(); }

API BodyCreationSettings *BodyCreationSettings_Create_2(ShapeSettings *s, f3 p, f4 q, uint8 m, uint16 l) { return new BodyCreationSettings(s, V(p), Q(q), EMotionType(m), l); }
API BodyCreationSettings *BodyCreationSettings_Create_3(Shape *s, f3 p, f4 q, uint8 m, uint16 l) { return new BodyCreationSettings(s, V(p), Q(q), EMotionType(m), l); }
API void BodyCreationSettings_Destroy(BodyCreationSettings *b) { delete b; }
API void BodyCreationSettings_SetLinearVelocity(BodyCreationSettings *b, f3 v) { b->mLinearVelocity = V(v); }
API void BodyCreationSettings_SetAngularVelocity(BodyCreationSettings *b, f3 v) { b->mAngularVelocity = V(v); }
API void BodyCreationSettings_SetUserData(BodyCreationSettings *b, uint64 v) { b->mUserData = v; }
API void BodyCreationSettings_SetMotionQuality(BodyCreationSettings *b, uint8 v) { b->mMotionQuality = EMotionQuality(v); }
#define BCS(N, T) API void BodyCreationSettings_Set##N(BodyCreationSettings *b, T v) { b->m##N = v; }
BCS(Friction, float) BCS(Restitution, float) BCS(LinearDamping, float) BCS(AngularDamping, float) BCS(MaxLinearVelocity, float) BCS(MaxAngularVelocity, float) BCS(NumVelocityStepsOverride, uint32) BCS(NumPositionStepsOverride, uint32)

API Body *BodyInterface_CreateBody(BodyInterface *i, BodyCreationSettings *s) { return i->CreateBody(*s); }
API void BodyInterface_DestroyBody(BodyInterface *i, uint32 b) { i->DestroyBody(BodyID(b)); }
API void BodyInterface_RemoveBody(BodyInterface *i, uint32 b) { i->RemoveBody(BodyID(b)); }
API uint32 BodyInterface_CreateAndAddBody(BodyInterface *i, BodyCreationSettings *s, int a) { return i->CreateAndAddBody(*s, EActivation(a)).GetIndexAndSequenceNumber(); }
API void BodyInterface_ActivateBody(BodyInterface *i, uint32 b) { i->ActivateBody(BodyID(b)); }
API void BodyInterface_DeactivateBody(BodyInterface *i, uint32 b) { i->DeactivateBody(BodyID(b)); }
API void BodyInterface_SetShape(BodyInterface *i, uint32 b, Shape *s, uint8 mass, int a) { i->SetShape(BodyID(b), s, mass != 0, EActivation(a)); }
API void BodyInterface_SetLinearAndAngularVelocity(BodyInterface *i, uint32 b, f3 v, f3 w) { i->SetLinearAndAngularVelocity(BodyID(b), V(v), V(w)); }
API void BodyInterface_SetLinearVelocity(BodyInterface *i, uint32 b, f3 v) { i->SetLinearVelocity(BodyID(b), V(v)); }
API void BodyInterface_AddLinearVelocity(BodyInterface *i, uint32 b, f3 v) { i->AddLinearVelocity(BodyID(b), V(v)); }
API void BodyInterface_AddImpulse(BodyInterface *i, uint32 b, f3 v) { i->AddImpulse(BodyID(b), V(v)); }
API void BodyInterface_AddImpulse_2(BodyInterface *i, uint32 b, f3 v, f3 p) { i->AddImpulse(BodyID(b), V(v), V(p)); }
API void BodyInterface_AddAngularImpulse(BodyInterface *i, uint32 b, f3 v) { i->AddAngularImpulse(BodyID(b), V(v)); }
API void BodyInterface_SetMotionType(BodyInterface *i, uint32 b, uint8 m, int a) { i->SetMotionType(BodyID(b), EMotionType(m), EActivation(a)); }
API void BodyInterface_SetMaxLinearVelocity(BodyInterface *i, uint32 b, float v) { i->SetMaxLinearVelocity(BodyID(b), v); }
API uint64 BodyInterface_GetUserData(BodyInterface *i, uint32 b) { return i->GetUserData(BodyID(b)); }
API void BodyInterface_GetLinearAndAngularVelocity(BodyInterface *i, uint32 b, f3 *v, f3 *w) { Vec3 a, c; i->GetLinearAndAngularVelocity(BodyID(b), a, c); *v = F(a); *w = F(c); }
struct Batch { BodyInterface *i; std::vector<BodyID> ids; BodyInterface::AddState state; bool done; };
API void *BodyInterface_PrepareAddBodies(BodyInterface *i, const uint32 *ids, size_t n)
{
    auto b = new Batch{ i, {}, nullptr, false }; b->ids.reserve(n); for (size_t k = 0; k < n; k++) b->ids.push_back(BodyID(ids[k]));
    b->state = i->AddBodiesPrepare(b->ids.data(), int(n)); return b;
}
API void Jolt_BodyAddBatchCommit(Batch *b, int a) { b->i->AddBodiesFinalize(b->ids.data(), int(b->ids.size()), b->state, EActivation(a)); b->done = true; }
API void Jolt_BodyAddBatchDestroy(Batch *b) { if (!b->done) b->i->AddBodiesAbort(b->ids.data(), int(b->ids.size()), b->state); delete b; }

API void BodyLockInterface_GetBodyStates(BodyLockInterface *l, const uint32 *ids, size_t n, BodyStateC *o, size_t)
{
    for (size_t k = 0; k < n; k++)
    {
        const Body *b = l->TryGetBody(BodyID(ids[k])); if (!b) { o[k] = {}; o[k].rot.w = 1; continue; }
        Quat q = b->GetRotation(); o[k] = { F(Vec3(b->GetPosition())), 1u | (b->IsActive() ? 2u : 0u), { q.GetX(), q.GetY(), q.GetZ(), q.GetW() }, F(b->GetLinearVelocity()), F(b->GetAngularVelocity()), b->GetUserData() };
    }
}
API BodyLockWrite *BodyLockWrite_Create(BodyLockInterface *l, uint32 b) { return new BodyLockWrite(*l, BodyID(b)); }
API void BodyLockWrite_Destroy(BodyLockWrite *l) { delete l; }
API Body *BodyLockWrite_GetBody(BodyLockWrite *l) { return &l->GetBody(); }

// Settings and shapes are counted: whoever is handed one holds one reference.
template <class T> static T *Own(T *t) { t->AddRef(); return t; }
API BoxShapeSettings *BoxShapeSettings_Create_2(f3 h, float r, PhysicsMaterial *m) { return Own(new BoxShapeSettings(V(h), r, m)); }
API CapsuleShapeSettings *CapsuleShapeSettings_Create_2(float h, float r, PhysicsMaterial *m) { return Own(new CapsuleShapeSettings(h, r, m)); }
API ConvexHullShapeSettings *ConvexHullShapeSettings_Create(const f3 *p, size_t n, float r, PhysicsMaterial *m) { Array<Vec3> a; a.reserve(n); for (size_t k = 0; k < n; k++) a.push_back(V(p[k])); return Own(new ConvexHullShapeSettings(a, r, m)); }
API RotatedTranslatedShapeSettings *RotatedTranslatedShapeSettings_Create_3(f3 p, f4 q, Shape *s) { return Own(new RotatedTranslatedShapeSettings(V(p), Q(q), s)); }
API StaticCompoundShapeSettings *StaticCompoundShapeSettings_Create() { return Own(new StaticCompoundShapeSettings()); }
API void CompoundShapeSettings_AddShape_2(CompoundShapeSettings *c, f3 p, f4 q, Shape *s, uint32 u) { c->AddShape(V(p), Q(q), s, u); }
API void ConvexShapeSettings_SetDensity(ConvexShapeSettings *s, float d) { s->SetDensity(d); }
API Shape *ShapeSettings_CreateShape(ShapeSettings *s)
{
    auto r = s->Create(); if (r.HasError()) { sError = r.GetError().c_str(); return nullptr; } return Own(const_cast<Shape *>(r.Get().GetPtr()));
}
API void ShapeSettings_SetUserData(ShapeSettings *s, uint64 u) { s->mUserData = u; }
API void ShapeSettings_Release(ShapeSettings *s) { s->Release(); }
API uint64 Shape_GetSubShapeUserData(Shape *s, uint32 id) { SubShapeID i; i.SetValue(id); return s->GetSubShapeUserData(i); }
API void Shape_AddRef(Shape *s) { s->AddRef(); }
API void Shape_Release(Shape *s) { s->Release(); }
API void PhysicsMaterial_Release(PhysicsMaterial *m) { m->Release(); }

#define DEL(T) API void T##_Destroy(T *t) { delete t; }
DEL(BodyFilter) DEL(BroadPhaseLayerFilter) DEL(ObjectLayerFilter) DEL(ShapeFilter) DEL(DefaultBroadPhaseLayerFilter) DEL(DefaultObjectLayerFilter) DEL(ObjectLayerPairFilter) DEL(ObjectVsBroadPhaseLayerFilter) DEL(ContactListener)
DEL(BroadPhaseLayerInterfaceTable) DEL(ObjectLayerPairFilterTable) DEL(ObjectVsBroadPhaseLayerFilterTable) DEL(PhysicsSystem) DEL(Factory) DEL(SpringSettings) DEL(TempAllocatorImplWithMallocFallback)
API void VehicleEngineSettings_Destroy(VehicleEngineSettings *) { }
API void VehicleEngine_Destroy(VehicleEngine *) { }
API void WheeledVehicleController_Destroy(WheeledVehicleController *) { }

API BroadPhaseLayerInterfaceTable *BroadPhaseLayerInterfaceTable_Create(uint32 o, uint32 b) { return new BroadPhaseLayerInterfaceTable(o, b); }
API void BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer(BroadPhaseLayerInterfaceTable *t, uint16 o, uint8 b) { t->MapObjectToBroadPhaseLayer(o, BroadPhaseLayer(b)); }
API ObjectLayerPairFilterTable *ObjectLayerPairFilterTable_Create(uint32 n) { return new ObjectLayerPairFilterTable(n); }
API void ObjectLayerPairFilterTable_EnableCollision(ObjectLayerPairFilterTable *t, uint16 a, uint16 b) { t->EnableCollision(a, b); }
API ObjectVsBroadPhaseLayerFilterTable *ObjectVsBroadPhaseLayerFilterTable_Create(BroadPhaseLayerInterface *i, uint32 nb, ObjectLayerPairFilter *f, uint32 no) { return new ObjectVsBroadPhaseLayerFilterTable(*i, nb, *f, no); }

API Factory *Factory_Create() { return new Factory(); }
API void Factory_SetInstance(Factory *f) { Factory::sInstance = f; }
API void Jolt_RegisterDefaultAllocator() { RegisterDefaultAllocator(); }
API void Jolt_RegisterTypes() { RegisterTypes(); }
API const char *Jolt_GetLastError() { return sError.empty() ? nullptr : sError.c_str(); }
API TempAllocatorImplWithMallocFallback *TempAllocatorImplWithMallocFallback_Create(uint32 n) { return new TempAllocatorImplWithMallocFallback(n); }
#ifdef __EMSCRIPTEN_PTHREADS__
API JobSystem *JobSystemThreadPool_Create(uint32 jobs, uint32 barriers, int threads) { return new JobSystemThreadPool(jobs, barriers, threads); }
#else
API JobSystem *JobSystemThreadPool_Create(uint32 jobs, uint32, int) { return new JobSystemSingleThreaded(jobs); }
#endif
API void JobSystemThreadPool_Destroy(JobSystem *j) { delete j; }

struct Events final : ContactListener
{
    std::vector<EventC> buf; std::atomic<uint32> n{ 0 }; uint32 mask;
    Events(uint32 cap, uint32 m) : buf(cap), mask(m) { }
    void Add(uint32 kind, const Body &a, const Body &b, const ContactManifold &m)
    {
        uint32 i = n++; if (i >= buf.size()) return; Vec3 p = Vec3::sZero(); for (Vec3 q : m.mRelativeContactPointsOn1) p += q; p /= float(m.mRelativeContactPointsOn1.size());
        buf[i] = { kind, a.GetID().GetIndexAndSequenceNumber(), b.GetID().GetIndexAndSequenceNumber(), m.mSubShapeID1.GetValue(), m.mSubShapeID2.GetValue(), m.mPenetrationDepth, F(m.mWorldSpaceNormal), F(Vec3(m.mBaseOffset) + p), a.GetUserData(), b.GetUserData() };
    }
    void OnContactAdded(const Body &a, const Body &b, const ContactManifold &m, ContactSettings &) override { if (mask & 1) Add(0, a, b, m); }
};
API Events *Jolt_ContactEventListenerCreate(uint32 cap, uint32 mask) { return new Events(cap, mask); }
API void Jolt_ContactEventListenerDestroy(Events *e) { delete e; }
API ContactListener *Jolt_ContactEventListenerGetBase(Events *e) { return e; }
API uint32 Jolt_ContactEventListenerDrain(Events *e, EventC *o, uint32 cap, uint32 *dropped)
{
    uint32 all = e->n, have = min(all, uint32(e->buf.size())), k = min(have, cap); memcpy(o, e->buf.data(), k * sizeof(EventC)); if (dropped) *dropped = all - k; e->n = 0; return k;
}
API void Jolt_ContactEventListenerClear(Events *e) { e->n = 0; }

API PhysicsSystem *PhysicsSystem_Create() { return new PhysicsSystem(); }
API void PhysicsSystem_Init(PhysicsSystem *s, uint32 bodies, uint32 mutexes, uint32 pairs, uint32 contacts, BroadPhaseLayerInterface *a, ObjectVsBroadPhaseLayerFilter *b, ObjectLayerPairFilter *c) { s->Init(bodies, mutexes, pairs, contacts, *a, *b, *c); }
API void PhysicsSystem_SetContactListener(PhysicsSystem *s, ContactListener *l) { s->SetContactListener(l); }
API BodyInterface *PhysicsSystem_GetBodyInterface(PhysicsSystem *s) { return &s->GetBodyInterface(); }
API const NarrowPhaseQuery *PhysicsSystem_GetNarrowPhaseQuery(PhysicsSystem *s) { return &s->GetNarrowPhaseQuery(); }
API const BodyLockInterfaceNoLock *PhysicsSystem_GetBodyLockInterfaceNoLock(PhysicsSystem *s) { return &s->GetBodyLockInterfaceNoLock(); }
API const BodyLockInterfaceLocking *PhysicsSystem_GetBodyLockInterface(PhysicsSystem *s) { return &s->GetBodyLockInterface(); }
API void PhysicsSystem_AddConstraint(PhysicsSystem *s, Constraint *c) { s->AddConstraint(c); }
API void PhysicsSystem_RemoveConstraint(PhysicsSystem *s, Constraint *c) { s->RemoveConstraint(c); }
API void PhysicsSystem_AddStepListener(PhysicsSystem *s, PhysicsStepListener *l) { s->AddStepListener(l); }
API void PhysicsSystem_RemoveStepListener(PhysicsSystem *s, PhysicsStepListener *l) { s->RemoveStepListener(l); }
API void PhysicsSystem_OptimizeBroadPhase(PhysicsSystem *s) { s->OptimizeBroadPhase(); }
API uint32 PhysicsSystem_Update(PhysicsSystem *s, float dt, int n, TempAllocator *t, JobSystem *j) { return uint32(s->Update(dt, n, t, j)); }
API void PhysicsSystem_SetGravity(PhysicsSystem *s, f3 g) { s->SetGravity(V(g)); }
API void PhysicsSystem_SetPhysicsSettings(PhysicsSystem *s, const PhysicsSettings *p) { s->SetPhysicsSettings(*p); }
API void PhysicsSystem_GetPhysicsSettings(PhysicsSystem *s, PhysicsSettings *p) { *p = s->GetPhysicsSettings(); }
API DefaultBroadPhaseLayerFilter *PhysicsSystem_GetDefaultBroadPhaseLayerFilter(PhysicsSystem *s, uint16 l) { return new DefaultBroadPhaseLayerFilter(s->GetDefaultBroadPhaseLayerFilter(l)); }
API DefaultObjectLayerFilter *PhysicsSystem_GetDefaultLayerFilter(PhysicsSystem *s, uint16 l) { return new DefaultObjectLayerFilter(s->GetDefaultLayerFilter(l)); }
API uint32 PhysicsSystem_GetActiveBodies_2(PhysicsSystem *s, uint8 t, uint32 *o, uint32 cap)
{
    uint32 n = s->GetNumActiveBodies(EBodyType(t)); const BodyID *a = s->GetActiveBodiesUnsafe(EBodyType(t)); for (uint32 k = 0; k < n && k < cap; k++) o[k] = a[k].GetIndexAndSequenceNumber(); return n;
}
API uint8 NarrowPhaseQuery_CastRay(NarrowPhaseQuery *q, const RayC *r, HitC *h, BroadPhaseLayerFilter *a, ObjectLayerFilter *b, BodyFilter *c)
{
    static const BroadPhaseLayerFilter da; static const ObjectLayerFilter db; static const BodyFilter dc;
    RayCastResult x; x.mFraction = h->fraction; x.mBodyID = BodyID(); bool ok = q->CastRay(RRayCast(V(r->origin), V(r->dir)), x, a ? *a : da, b ? *b : db, c ? *c : dc);
    if (ok) *h = { x.mBodyID.GetIndexAndSequenceNumber(), x.mFraction, x.mSubShapeID2.GetValue() }; return ok;
}

API f4 Plane_Create_3(f3 n, float c) { return { n.x, n.y, n.z, c }; }
API CharacterVirtualSettings *CharacterVirtualSettings_Create() { return Own(new CharacterVirtualSettings()); }
API void CharacterVirtualSettings_SetMass(CharacterVirtualSettings *s, float v) { s->mMass = v; }
API void CharacterVirtualSettings_SetMaxStrength(CharacterVirtualSettings *s, float v) { s->mMaxStrength = v; }
API void CharacterBaseSettings_SetMaxSlopeAngle(CharacterBaseSettings *s, float v) { s->mMaxSlopeAngle = v; }
API void CharacterBaseSettings_SetShape(CharacterBaseSettings *s, Shape *v) { s->mShape = v; }
API void CharacterBaseSettings_SetSupportingVolume(CharacterBaseSettings *s, f4 p) { s->mSupportingVolume = Plane(Vec3(p.x, p.y, p.z), p.w); }
API void CharacterBaseSettings_SetUp(CharacterBaseSettings *s, f3 v) { s->mUp = V(v); }
API void CharacterBaseSettings_Release(CharacterBaseSettings *s) { s->Release(); }
API CharacterVirtual *CharacterVirtual_Create_2(CharacterVirtualSettings *s, f3 p, f4 q, PhysicsSystem *w) { return Own(new CharacterVirtual(s, V(p), Q(q), w)); }
API void CharacterBase_Release(CharacterBase *c) { c->Release(); }
API int CharacterBase_GetGroundState(CharacterBase *c) { return int(c->GetGroundState()); }
API f3 CharacterBase_GetGroundVelocity(CharacterBase *c) { return F(c->GetGroundVelocity()); }
API f3 CharacterVirtual_GetLinearVelocity(CharacterVirtual *c) { return F(c->GetLinearVelocity()); }
API f3 CharacterVirtual_GetPosition(CharacterVirtual *c) { return F(Vec3(c->GetPosition())); }
API void CharacterVirtual_SetLinearVelocity(CharacterVirtual *c, f3 v) { c->SetLinearVelocity(V(v)); }
API void CharacterVirtual_SetPosition(CharacterVirtual *c, f3 v) { c->SetPosition(V(v)); }
API void CharacterVirtual_UpdateGroundVelocity(CharacterVirtual *c) { c->UpdateGroundVelocity(); }
API void CharacterVirtual_ExtendedUpdate(CharacterVirtual *c, float dt, f3 g, const StepC *s, BroadPhaseLayerFilter *a, ObjectLayerFilter *b, BodyFilter *d, ShapeFilter *e, TempAllocator *t)
{
    static const BroadPhaseLayerFilter da; static const ObjectLayerFilter db; static const BodyFilter dd; static const ShapeFilter de; CharacterVirtual::ExtendedUpdateSettings x;
    x.mStickToFloorStepDown = V(s->down); x.mWalkStairsStepUp = V(s->up); x.mWalkStairsMinStepForward = s->minForward; x.mWalkStairsStepForwardTest = s->forwardTest; x.mWalkStairsCosAngleForwardContact = s->cosForward; x.mWalkStairsStepDownExtra = V(s->extra);
    c->ExtendedUpdate(dt, V(g), x, a ? *a : da, b ? *b : db, d ? *d : dd, e ? *e : de, *t);
}

API SpringSettings *SpringSettings_Create_2(uint8 m, float f, float d) { return new SpringSettings(ESpringMode(m), f, d); }
API WheelSettingsWV *WheelSettingsWV_Create() { return Own(new WheelSettingsWV()); }
API void WheelSettings_Release(WheelSettings *w) { w->Release(); }
API void WheelSettings_SetPosition(WheelSettings *w, f3 v) { w->mPosition = V(v); }
API void WheelSettings_SetSuspensionSpring(WheelSettings *w, SpringSettings *s) { w->mSuspensionSpring = *s; }
#define WH(T, N) API void T##_Set##N(T *w, float v) { w->m##N = v; }
WH(WheelSettings, SuspensionMinLength) WH(WheelSettings, SuspensionMaxLength) WH(WheelSettings, Radius) WH(WheelSettings, Width) WH(WheelSettingsWV, MaxSteerAngle) WH(WheelSettingsWV, MaxBrakeTorque) WH(WheelSettingsWV, MaxHandBrakeTorque)
API VehicleConstraintSettings *VehicleConstraintSettings_Create() { return Own(new VehicleConstraintSettings()); }
API void VehicleConstraintSettings_SetUp(VehicleConstraintSettings *s, f3 v) { s->mUp = V(v); }
API void VehicleConstraintSettings_SetForward(VehicleConstraintSettings *s, f3 v) { s->mForward = V(v); }
API void VehicleConstraintSettings_SetMaxPitchRollAngle(VehicleConstraintSettings *s, float v) { s->mMaxPitchRollAngle = v; }
API void VehicleConstraintSettings_SetWheels(VehicleConstraintSettings *s, WheelSettings **w, size_t n) { s->mWheels.clear(); for (size_t k = 0; k < n; k++) s->mWheels.push_back(w[k]); }
API void VehicleConstraintSettings_SetController(VehicleConstraintSettings *s, VehicleControllerSettings *c) { s->mController = c; }
API void ConstraintSettings_Release(ConstraintSettings *s) { s->Release(); }
API WheeledVehicleControllerSettings *WheeledVehicleControllerSettings_Create() { return Own(new WheeledVehicleControllerSettings()); }
API void VehicleControllerSettings_Release(VehicleControllerSettings *s) { s->Release(); }
API VehicleEngineSettings *WheeledVehicleControllerSettings_GetEngine(WheeledVehicleControllerSettings *s) { return &s->mEngine; }
API void VehicleEngineSettings_SetMaxTorque(VehicleEngineSettings *s, float v) { s->mMaxTorque = v; }
API void WheeledVehicleControllerSettings_SetDifferentials(WheeledVehicleControllerSettings *s, const DiffC *d, size_t n)
{
    s->mDifferentials.clear(); for (size_t k = 0; k < n; k++) { VehicleDifferentialSettings x; x.mLeftWheel = d[k].left; x.mRightWheel = d[k].right; x.mDifferentialRatio = d[k].ratio; x.mLeftRightSplit = d[k].split; x.mLimitedSlipRatio = d[k].slip; x.mEngineTorqueRatio = d[k].torque; s->mDifferentials.push_back(x); }
}
API VehicleCollisionTesterCastCylinder *VehicleCollisionTesterCastCylinder_Create(uint16 l, float f) { return Own(new VehicleCollisionTesterCastCylinder(l, f)); }
API void VehicleCollisionTester_Release(VehicleCollisionTester *t) { t->Release(); }
API VehicleConstraint *VehicleConstraint_Create(Body *b, VehicleConstraintSettings *s) { return Own(new VehicleConstraint(*b, *s)); }
API void Constraint_Release(Constraint *c) { c->Release(); }
API void VehicleConstraint_SetVehicleCollisionTester(VehicleConstraint *c, VehicleCollisionTester *t) { c->SetVehicleCollisionTester(t); }
API VehicleController *VehicleConstraint_GetController(VehicleConstraint *c) { return c->GetController(); }
API PhysicsStepListener *VehicleConstraint_AsPhysicsStepListener(VehicleConstraint *c) { return c; }
API WheeledVehicleController *VehicleController_AsWheeledVehicleController(VehicleController *c) { return static_cast<WheeledVehicleController *>(c); }
API f44 VehicleConstraint_GetWheelWorldTransform(VehicleConstraint *c, uint32 i, f3 r, f3 u, uint32 *n) { *n = uint32(c->GetWheels().size()); Mat44 m = c->GetWheelWorldTransform(i, V(r), V(u)).ToMat44(); f44 o; for (int k = 0; k < 4; k++) { Vec4 v = m.GetColumn4(k); o.c[k] = { v.GetX(), v.GetY(), v.GetZ(), v.GetW() }; } return o; }
API void WheeledVehicleController_SetHandBrakeInput(WheeledVehicleController *c, float v) { c->SetHandBrakeInput(v); }
API void WheeledVehicleController_SetDriverInput(WheeledVehicleController *c, float f, float r, float b, float h) { c->SetDriverInput(f, r, b, h); }
API VehicleEngine *WheeledVehicleController_GetEngine(WheeledVehicleController *c) { return &c->GetEngine(); }
API float VehicleEngine_GetCurrentRPM(VehicleEngine *e) { return e->GetCurrentRPM(); }

#ifdef __EMSCRIPTEN_PTHREADS__
// .NET 10 gives every browser thread the same id, so its System.Threading.Lock lets everyone in at once (dotnet/runtime issue 129900).
// The game links with --wrap for that one function, which sends .NET here instead.
static std::atomic<uint32> sThreads{ 0 }; static thread_local uint32 sThreadId = 0;
API uint32 __wrap_SystemNative_TryGetUInt32OSThreadId() { if (sThreadId == 0) sThreadId = ++sThreads; return sThreadId; }
#endif
