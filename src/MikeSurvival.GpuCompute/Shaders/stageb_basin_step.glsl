#version 450

// Geological rivers. See design/stage-b-rivers.md for the governing equations.
#define BIG 1.0e30
#define KSWEEP 16

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) buffer FBuf { float F[]; };
layout(set = 0, binding = 1, std430) buffer UBuf { uint U[]; };
layout(set = 0, binding = 2, std430) buffer SBuf { uint S[]; };
layout(set = 0, binding = 3, std430) readonly buffer StepParamsBuf
{
    uint W;
    uint H;
    uint total;
    uint tilesX;
    uint tilesY;
    float dx;
    float invDx;
    float cellArea;
    float dtYears;
    float invHStarWeath;
    float wallRetreatMeters;
    float rockSoilDensityRatio;
    float minBedRel;
    float invHillScSq;
    float hillMaxAngle;
    float invRefRunoffScale;
    float invAlluvHStar;
    float manningN;
    float rhoG;
    float invSubmergedRhoG;
    float critShields;
    float soilK;
    float depRatioG;
    float baseAslMeters;
    float strikeCos;
    float strikeSin;
    uint outletAxis;
    float outletControl;
    float outletDistance;
    float baseQ;
    float rockK;
    float bareProduction;
    float depletionBase;
    float depletionFault;
    float substrate;
    float hillDiff;
} sp;
layout(set = 0, binding = 4, std430) readonly buffer TileMetaBuf { uint TileMeta[]; };
layout(set = 0, binding = 5, std430) buffer TileDirtyABuf { uint TileDirtyA[]; };
layout(set = 0, binding = 6, std430) buffer TileDirtyBBuf { uint TileDirtyB[]; };

layout(set = 0, binding = 7, std430) coherent buffer ColumnBuf { vec4 columns[]; };

layout(set = 0, binding = 9, std430) buffer TransientBank { float X[]; };
layout(push_constant, std430) uniform PC
{
    uint passId;
    uint ping;
    uint checkChange;
    uint pad0;
} pc;

// Persistent terrain, then the network and compensated ping-pong planes.
#define F_ZBED 0u
#define F_HREG 1u
#define F_ZSURF 2u
#define F_FRACTURE 3u
#define F_JOINTS 4u
#define F_ERODF 5u
#define F_FRACW 6u
#define F_D50 7u
#define F_Q 8u
#define F_WSUM 9u
#define F_WSUM_LO 10u
#define F_FILLED 11u
#define F_SEDE 12u
#define F_MOMENT 13u
#define F_IN 14u
#define F_IN_MOMENT 15u
#define F_PING_A 16u
#define F_PING_B 17u
#define F_RANK 18u
#define F_RANK_B 19u
#define F_MASS_A 20u
#define F_MASS_B 21u

// Thermal and hydraulic forcing expire before sediment redistribution.
#define F_STAGE 13u
#define F_DEPTH 14u
#define F_GRADE 15u
#define F_LOSS_SOIL 15u
#define F_LOSS_ROCK 14u
#define F_MOBILITY 18u
#define F_AXIS 20u

// Uint fields
#define U_FLAGS   0u
#define U_ROUTE  1u

// Cell flags in U_FLAGS
#define FLAG_IN_BASIN    1u
#define FLAG_ACTIVE_HALO 2u
#define FLAG_OUTLET      4u
#define FLAG_POUR_THROAT 8u
#define FLAG_BORDER_RING 16u

// Tile metadata flags in TileMeta[]
#define TILE_HAS_HALO    1u
#define TILE_HAS_PF_CELL 2u // InBasin or BorderRing
#define TILE_HAS_INBASIN 4u

shared float s0[324];
shared float s1[324];
shared float momA[324], momB[324];
shared float lowA[324];
shared float lowB[324];
shared uint sTileActive;
shared uint sBitChg;
shared uint sChg;
shared uint sMaxD;

const float SQRT2 = 1.4142135623730951;
const float INV_SQRT2 = 0.7071067811865475;
const int DX8[8] = int[8](1, 1, 0, -1, -1, -1, 0, 1);
const int DZ8[8] = int[8](0, 1, 1, 1, 0, -1, -1, -1);
const float DIRF[8] = float[8](1.0, INV_SQRT2, 1.0, INV_SQRT2, 1.0, INV_SQRT2, 1.0, INV_SQRT2);

float dist8(int d) { return (d & 1) == 0 ? sp.dx : sp.dx * SQRT2; }
// All route indices are logical, including neighbors across storage pages.
uint Pack(uint c)
{
    uint z=c/sp.W, x=c-z*sp.W;
    uint tile=(z>>4u)*sp.tilesX+(x>>4u);
    return (TileMeta[tile]&0xffffff00u) + ((z&15u)<<4u) + (x&15u);
}
uint FI(uint field, uint c) { return field*sp.total+Pack(c); }
uint XI(uint field, uint c) { return (field-11u)*sp.total+Pack(c); }
uint UI(uint field, uint c) { return field*sp.total+Pack(c); }

// A corner path must clear its lower adjoining face. Isolated catchment
// corners still exchange drainage when neither face is in the basin [D].
float sill(uint c, int sx, int sz)
{
    uint a = uint(int(c)+sx), b = uint(int(c)+sz*int(sp.W));
    float za = (U[UI(U_FLAGS,a)] & FLAG_IN_BASIN) != 0u ? F[FI(F_ZSURF,a)] : BIG;
    float zb = (U[UI(U_FLAGS,b)] & FLAG_IN_BASIN) != 0u ? F[FI(F_ZSURF,b)] : BIG;
    float low = min(za,zb);
    return low == BIG ? -BIG : low;
}

// Uniform-control-flow Active-Tile Dirty-Bit gate for K=16 iterative sweeps.
// Clears this tile's write-side dirty bit and wakes up iff this tile is PF-active and
// itself or any of its 8 neighboring tiles was dirty on the previous dispatch.
bool enterDirtyTile(int lid, uint myTile)
{
    if (lid == 0)
    {
        uint isActive = 0u;
        if ((TileMeta[myTile] & TILE_HAS_PF_CELL) != 0u)
        {
            int tx = int(gl_WorkGroupID.x);
            int ty = int(gl_WorkGroupID.y);
            int tx0 = max(0, tx - 1);
            int tx1 = min(int(sp.tilesX) - 1, tx + 1);
            int ty0 = max(0, ty - 1);
            int ty1 = min(int(sp.tilesY) - 1, ty + 1);
            for (int ny = ty0; ny <= ty1 && isActive == 0u; ny++)
            {
                uint row = uint(ny) * sp.tilesX;
                for (int nx = tx0; nx <= tx1; nx++)
                {
                    uint v = (pc.ping == 0u) ? TileDirtyA[row + uint(nx)] : TileDirtyB[row + uint(nx)];
                    if (v != 0u) { isActive = 1u; break; }
                }
            }
        }
        sTileActive = isActive;
        if (pc.ping == 0u) TileDirtyB[myTile] = 0u;
        else TileDirtyA[myTile] = 0u;
    }
    barrier();
    return sTileActive != 0u;
}

void reportDirtyAndChange(int lid, uint myTile, bool bitDiff, bool convChg, float delta)
{
    if (lid == 0) { sBitChg = 0u; sChg = 0u; sMaxD = 0u; }
    barrier();
    if (bitDiff) atomicOr(sBitChg, 1u);
    if (convChg)
    {
        atomicAdd(sChg, 1u);
        atomicMax(sMaxD, floatBitsToUint(delta));
    }
    barrier();
    if (lid == 0)
    {
        if (sBitChg != 0u || sChg != 0u)
        {
            if (pc.ping == 0u) TileDirtyB[myTile] = 1u;
            else TileDirtyA[myTile] = 1u;
        }
        if (pc.checkChange != 0u && sChg > 0u)
        {
            atomicAdd(S[0], sChg);
            atomicMax(S[1], sMaxD);
        }
    }
}

void initTileDirtyForSweep(int lid, uint myTile)
{
    if (lid == 0)
    {
        TileDirtyA[myTile] = ((TileMeta[myTile] & TILE_HAS_PF_CELL) != 0u) ? 1u : 0u;
        TileDirtyB[myTile] = 0u;
    }
}

uint firstColumn(uint flags) { return ((flags >> 6u)-1u)*16u; }
uint sideCount(uint flags) { return (flags & 32u) != 0u ? 8u : 4u; }



int steepest(uint c) { return int(U[UI(U_ROUTE,c)]&255u); }
uint adjacent(uint c,int d) { return uint(int(c)+DX8[d]+DZ8[d]*int(sp.W)); }
bool interior(int x,int z) { return x>=0 && z>=0 && x<int(sp.W) && z<int(sp.H); }
bool exists(int x,int z)
{
    return interior(x,z) && (U[UI(U_FLAGS,uint(x)+sp.W*uint(z))]&FLAG_IN_BASIN)!=0u;
}
float mixGrain(float retained,float oldSize,float added,float incomingSize)
{
    if (added<=0.0) return oldSize;
    if (retained<=0.0) return incomingSize;
    return oldSize*exp((added/(retained+added))*log(incomingSize/oldSize));
}

// @clasts
// @materials

uint resolution(uint fl) { return (fl>>6u)==0u ? 1u : sideCount(fl); }
float columnSurface(uint c,uint j)
{
    vec2 a=columns[j].xy;
    return F[FI(F_ZBED,c)]+(a.x+a.y);
}
float opening(int d,float grade,bool isFlat)
{
    return DIRF[d]*(isFlat ? 1.0 : sqrt(grade));
}

// Preserve the carried rounding residual of each flux. Critical when
// Q/R greatly exceeds one cell and the captured fraction is below 1 ulp.
vec2 plusFlux(vec2 a,vec2 b)
{
    precise float sum=a.x+b.x;
    precise float x=sum-a.x;
    precise float error=((a.x-(sum-x))+(b.x-x))+(a.y+b.y);
    precise float high=sum+error;
    precise float low=error-(high-sum);
    return vec2(high,low);
}

// Descending spill edges have priority. On a isFlat only a strictly
// decreasing rank can receive flow, giving a DAG even on a level lake.
void buildNetwork(uint c,int x,int z,bool mouth)
{
    float level=X[XI(F_FILLED,c)], rank=X[XI(F_RANK,c)];
    uint mask=0u; int axis=255;
    vec2 total=vec2(0.0); float grade=0.0;
    bool isFlat=true;
    if (mouth)
    {
        grade=max(0.0,level-sp.outletControl)/sp.outletDistance;
    }
    else for(int d=0;d<8;++d)
    {
        if (!exists(x+DX8[d],z+DZ8[d])) continue;
        uint a=adjacent(c,d);
        if ((d&1)!=0 && sill(c,DX8[d],DZ8[d])>level) continue;
        float drop=level-X[XI(F_FILLED,a)];
        if (drop<0.0 || (drop==0.0 && (!isFlat || X[XI(F_RANK,a)]>=rank))) continue;
        if (isFlat && drop>0.0)
        {
            isFlat=false; mask=0u; axis=255; total=vec2(0.0);
        }
        float g=drop/dist8(d);
        if (axis==255 || g>grade) { axis=d; grade=g; }
        total=plusFlux(total,vec2(opening(d,g,isFlat),0.0));
        mask|=1u<<d;
    }
    F[FI(F_WSUM,c)]=total.x;
    if (!mouth) F[FI(F_WSUM_LO,c)]=total.y;
    X[XI(F_GRADE,c)]=grade;
    U[UI(U_ROUTE,c)]=uint(axis)|(mask<<8u)|(uint(isFlat)<<16u);
}

vec2 fluxShare(uint a,uint c,int d)
{
    uint code=U[UI(U_ROUTE,a)];
    if ((code&(256u<<d))==0u) return vec2(0.0);
    if (bitCount((code>>8u)&255u)==1) return vec2(1.0,0.0);
    float g=(X[XI(F_FILLED,a)]-X[XI(F_FILLED,c)])/dist8(d);
    float w=opening(d,g,(code&65536u)!=0u), sum=F[FI(F_WSUM,a)];
    precise float ratio=w/sum;
    precise float residual=(fma(-ratio,sum,w)-ratio*F[FI(F_WSUM_LO,a)])/sum;
    return vec2(ratio,residual);
}

void sweep(uint c,int gx,int gz,int lid,uint tile,bool inB,bool fill,bool sediment)
{
    if (!enterDirtyTile(lid,tile)) return;
    uint high=fill ? F_FILLED : F_PING_A;
    uint src=pc.ping==0u ? high : F_PING_B, dst=pc.ping==0u ? F_PING_B : high;
    uint srcLo=pc.ping==0u ? F_RANK : F_RANK_B, dstLo=pc.ping==0u ? F_RANK_B : F_RANK;
    if (!fill && !sediment) { srcLo=pc.ping==0u ? F_MASS_A : F_MASS_B; dstLo=pc.ping==0u ? F_MASS_B : F_MASS_A; }
    uint srcM=pc.ping==0u ? F_MASS_A : F_MASS_B, dstM=pc.ping==0u ? F_MASS_B : F_MASS_A;
    int bx=int(gl_WorkGroupID.x)*16, bz=int(gl_WorkGroupID.y)*16;
    int me=(gz-bz+1)*18+gx-bx+1;
    for(int k=lid;k<324;k+=256)
    {
        int x=bx+k%18-1,z=bz+k/18-1;
        uint a=uint(x)+uint(z)*sp.W;
        bool valid=exists(x,z);
        s0[k]=s1[k]=valid ? X[XI(src,a)] : (fill ? BIG : 0.0);
        lowA[k]=lowB[k]=valid ? X[XI(srcLo,a)] : 0.0;
        if (sediment) momA[k]=momB[k]=valid ? X[XI(srcM,a)] : 0.0;
    }
    float local=0.0, localMoment=0.0, capture=0.0;
    vec2 coefficients[8];
    if (inB)
    {
        local=fill ? F[FI(F_ZSURF,c)] : sediment ? X[XI(F_SEDE,c)] : sp.baseQ;
        if (sediment)
        {
            localMoment=X[XI(F_MOMENT,c)];
            capture=sp.depRatioG*sp.cellArea/(sp.depRatioG*sp.cellArea+sp.invRefRunoffScale*F[FI(F_Q,c)]);
            if (steepest(c)==255 && (U[UI(U_FLAGS,c)]&FLAG_POUR_THROAT)==0u) capture=1.0;
        }
        for(int d=0;d<8;++d)
        {
            bool valid=exists(gx+DX8[d],gz+DZ8[d]);
            if (fill) coefficients[d].x=valid && (d&1)!=0 ? max(local,sill(c,DX8[d],DZ8[d])) : local;
            else coefficients[d]=valid ? fluxShare(adjacent(c,d),c,(d+4)&7) : vec2(0.0);
        }
    }
    barrier();
    vec2 initial=vec2(s0[me],lowA[me]), value=initial;
    float initialM=sediment ? momA[me] : 0.0, moment=initialM;
    for(int sweepIndex=0;sweepIndex<KSWEEP;++sweepIndex)
    {
        bool even=(sweepIndex&1)==0;
        if (inB)
        {
            if (!fill) { value=vec2(local,0.0); moment=localMoment; }
            for(int d=0;d<8;++d)
            {
                float a=coefficients[d].x;
                if (!fill && a==0.0) continue;
                int j=me+DX8[d]+18*DZ8[d];
                vec2 upstream=even ? vec2(s0[j],lowA[j]) : vec2(s1[j],lowB[j]);
                if (fill)
                {
                    float level=max(a,upstream.x);
                    float rank=level>upstream.x ? 0.0 : upstream.y+1.0;
                    if (level<value.x || (level==value.x && rank<value.y)) value=vec2(level,rank);
                }
                else
                {
                    precise float product=upstream.x*a;
                    precise float correction=fma(upstream.x,a,-product)+upstream.y*a+upstream.x*coefficients[d].y;
                    value=plusFlux(value,vec2(product,correction));
                    if (sediment) moment+=a*(even?momA[j]:momB[j]);
                }
            }
            if (sediment)
            {
                if (sweepIndex==KSWEEP-1)
                {
                    X[XI(F_IN,c)]=value.x;
                    X[XI(F_IN_MOMENT,c)]=moment;
                }
                value=plusFlux(value,-capture*value);
                moment-=capture*moment;
            }
            if (even) { s1[me]=value.x; lowB[me]=value.y; if (sediment) momB[me]=moment; }
            else { s0[me]=value.x; lowA[me]=value.y; if (sediment) momA[me]=moment; }
        }
        barrier();
    }
    if (inB)
    {
        X[XI(dst,c)]=value.x;
        X[XI(dstLo,c)]=value.y;
        if (sediment) X[XI(dstM,c)]=moment;
        else if (!fill)
        {
            F[FI(F_Q,c)]=value.x;
            if ((U[UI(U_FLAGS,c)]&FLAG_POUR_THROAT)!=0u) S[14]=floatBitsToUint(value.x);
        }
    }
    bool changed=inB && (value!=initial || moment!=initialM);
    reportDirtyAndChange(lid,tile,changed,changed,abs(value.x-initial.x));
}


// For an open end lacking an observed axis, continue the strongest inflow.
int flowAxis(uint c,int x,int z)
{
    int axis=steepest(c);
    if (axis<8) return axis;
    if (sp.outletAxis<8u) return int(sp.outletAxis);
    float best=0.0;
    for(int d=0;d<8;++d)
    {
        if (!exists(x-DX8[d],z-DZ8[d])) continue;
        uint a=adjacent(c,(d+4)&7);
        float flow=F[FI(F_Q,a)]*fluxShare(a,c,d).x;
        if (flow>best) { best=flow; axis=d; }
    }
    return axis<8 ? axis : 0;
}

void normalDepth(uint c,int x,int z)
{
    int axis=flowAxis(c,x,z);
    float slope=X[XI(F_GRADE,c)];
    float target=slope>0.0 ? sp.manningN*F[FI(F_Q,c)]/(dist8(axis)*sqrt(slope)) : 0.0;
    X[XI(F_DEPTH,c)]=pow(target,0.6);
    X[XI(F_AXIS,c)]=float(axis);
}
void section(uint c,int x,int z)
{
    int side=(int(X[XI(F_AXIS,c)])+2)&7;
    float h=X[XI(F_DEPTH,c)];
    X[XI(F_STAGE,c)]=h;
    for(int j=0;j<2;++j)
    {
        int d=(side+4*j)&7;
        float dh=exists(x+DX8[d],z+DZ8[d]) ? X[XI(F_DEPTH,adjacent(c,d))]-h : 0.0;
        X[XI(j==0 ? F_PING_A : F_PING_B,c)]=dh;
    }
}
float stripDepth(float h,vec2 gradient,float offset)
{
    return max(0.0,h+abs(offset)*(offset>0.0 ? gradient.x : gradient.y));
}
float mobility(float h,float criticalDepth)
{
    return h>criticalDepth ? 1.0-criticalDepth/h : 0.0;
}

void allocatePatch(uint c,uint fl)
{
    float h=X[XI(F_DEPTH,c)];
    if (h<=0.0 || resolution(fl)>1u) return;
    float grain=F[FI(F_D50,c)];
    float criticalDepth=sp.critShields*grain/(sp.rhoG*sp.invSubmergedRhoG*X[XI(F_GRADE,c)]);
    vec2 gradient=vec2(X[XI(F_PING_A,c)],X[XI(F_PING_B,c)]);
    float sum=0.0;
    for(int i=0;i<8;++i) sum+=pow(stripDepth(h,gradient,(float(i)-3.5)/8.0),5.0/3.0);
    float scale=h/pow(sum/8.0,0.6);
    vec2 error=vec2(0.0);
    bool moving=false;
    for(int i=0;i<8;i+=2)
    {
        float a=scale*stripDepth(h,gradient,(float(i)-3.5)/8.0);
        float b=scale*stripDepth(h,gradient,(float(i)-2.5)/8.0);
        error=max(error,vec2(max(abs(a-h),abs(b-h)),0.5*abs(a-b)));
        moving=moving || max(a,b)>criticalDepth;
    }
    if (!moving || error.x<=grain) return;
    bool fine=error.y>grain;
    uint chunk=atomicAdd(S[5],fine ? 4u : 1u);
    X[XI(F_AXIS,c)]+=8.0;
    U[UI(U_FLAGS,c)]=fl|((chunk+1u)<<6u)|(fine ? 32u : 0u);
}

void distributePower(uint c,uint fl)
{
    uint n=resolution(fl);
    float h=X[XI(F_DEPTH,c)], soil=F[FI(F_HREG,c)];
    float crit=h>0.0 ? sp.critShields*F[FI(F_D50,c)]/(sp.rhoG*sp.invSubmergedRhoG*X[XI(F_GRADE,c)]) : BIG;
    if (n==1u) { X[XI(F_MOBILITY,c)]=mobility(h,crit); return; }
    uint start=firstColumn(fl);
    int axis=(int(X[XI(F_AXIS,c)])&7);
    vec2 gradient=vec2(X[XI(F_PING_A,c)],X[XI(F_PING_B,c)]);
    vec2 crossFlow=vec2(-DZ8[axis],DX8[axis]);
    float sum=0.0;
    for(uint i=0u;i<n*n;++i)
    {
        vec4 a=columns[start+i];
        if (X[XI(F_AXIS,c)]>=8.0) a.y=soil;
        vec2 offset=(vec2(i%n,i/n)+0.5)/float(n)-0.5;
        float t=dot(crossFlow,offset)*DIRF[axis]*DIRF[axis];
        float depth=max(0.0,stripDepth(h,gradient,t)+soil-(a.x+a.y));
        a.z=pow(depth,5.0/3.0);
        sum+=a.z;
        columns[start+i]=a;
    }
    float total=0.0;
    for(uint i=0u;i<n*n;++i)
    {
        float share=sum>0.0 ? columns[start+i].z*float(n*n)/sum : 0.0;
        float work=share*mobility(h*pow(share,0.6),crit);
        columns[start+i].z=work;
        total+=work;
    }
    X[XI(F_MOBILITY,c)]=total/float(n*n);
}

// Solve the terminal gradient with the exact SPACE exposure integral.
// In dimensionless work x the cover is log(1+(exp(initial)-1)*exp(-x)).
// Shift the logarithm by the smaller of cover and work to avoid overflow.
vec2 entrain(float soil,float rock,float receiver,float alpha,float ratio)
{
    float drop=(rock-receiver)+soil;
    if (drop<=0.0 || alpha<=0.0) return vec2(0.0);
    float room=max(0.0,rock-max(receiver,sp.minBedRel));
    if (soil==0.0) return vec2(0.0,min(room,drop*(alpha*ratio/(1.0+alpha*ratio))));
    float x=soil*sp.invAlluvHStar;
    float covered=1.0-exp(-x);
    float lo=0.0,hi=drop;
    float d=drop/(1.0+alpha*max(1.0,ratio));
    vec2 loss=vec2(0.0);
    for(int k=0;k<32;++k)
    {
        float work=alpha*d, y=work*sp.invAlluvHStar;
        float shift=min(x,y), bare=exp(shift-x);
        float sum=bare+covered*exp(shift-y);
        loss.x=clamp((shift-log(sum))/sp.invAlluvHStar,0.0,min(soil,work));
        float incision=(work-loss.x)*ratio;
        loss.y=min(room,incision);
        float residual=d+(loss.x+loss.y)-drop;
        if (residual==0.0) break;
        if (residual<0.0) lo=d; else hi=d;
        float exposed=bare/sum;
        float derivative=1.0+alpha*((1.0-exposed)+(incision<room ? ratio*exposed : 0.0));
        float next=d-residual/derivative;
        if (next==d) break;
        if (!(lo<next && next<hi)) next=(lo+hi)*0.5;
        if (next==d) break;
        d=next;
    }
    loss.x=min(drop,loss.x);
    loss.y=min(drop-loss.x,loss.y);
    return loss;
}

// A straight ray leaving the parent intersects one or more abutting
// columns. A diagonal ray continues through a single contacting corner.
float face(uint target,float terminal,ivec2 exitDir,ivec2 axis,ivec2 location,
           uint n,out uint other)
{
    uint fl=U[UI(U_FLAGS,target)];
    other=resolution(fl);
    if (other==1u) return terminal;
    uvec2 point=uvec2(location)*other/n;
    if (exitDir.x!=0) point.x=exitDir.x>0 ? 0u : other-1u;
    if (exitDir.y!=0) point.y=exitDir.y>0 ? 0u : other-1u;
    uint span=max(1u,other/n);
    if (axis.x*axis.y!=0)
    {
        if (exitDir.x==0 && axis.x<0) point.x+=span-1u;
        if (exitDir.y==0 && axis.y<0) point.y+=span-1u;
        span=1u;
    }
    float sum=0.0;
    for(uint i=0u;i<span;++i)
    {
        uint j=point.x+point.y*other+i*(exitDir.x==0 ? 1u : other);
        vec2 a=columns[firstColumn(fl)+j].xy;
        sum+=a.x+a.y;
    }
    return F[FI(F_ZBED,target)]+sum/float(span);
}

vec2 incise(uint c,float receiver,vec2 side,bool mouth)
{
    uint fl=U[UI(U_FLAGS,c)],n=resolution(fl),start=firstColumn(fl);
    int d=mouth ? (int(X[XI(F_AXIS,c)])&7) : steepest(c);
    ivec2 axis=ivec2(DX8[d],DZ8[d]);
    float power=sp.soilK*sp.dtYears*sqrt(F[FI(F_Q,c)]*sp.invRefRunoffScale);
    float ratio=sp.rockK*F[FI(F_ERODF,c)]/sp.soilK,bed=F[FI(F_ZBED,c)];
    vec2 total=vec2(0.0);
    for(uint k=0u;k<n*n;++k)
    {
        int x=int(k%n),z=int(k/n);
        ivec2 pos=ivec2(axis.x>0 ? int(n)-1-x : x, axis.y>0 ? int(n)-1-z : z);
        uint i=start+uint(pos.y)*n+uint(pos.x);
        vec3 a=n>1u ? columns[i].xyz : vec3(0.0,F[FI(F_HREG,c)],X[XI(F_MOBILITY,c)]);
        if (a.z<=0.0) continue;
        ivec2 next=pos+axis;
        ivec2 exitDir=ivec2(next.x<0 || next.x>=int(n) ? axis.x : 0,next.y<0 || next.y>=int(n) ? axis.y : 0);
        float control, distance=dist8(d)/float(n);
        if (exitDir==ivec2(0))
            control=columnSurface(c,start+uint(next.y)*n+uint(next.x));
        else if (mouth)
        {
            control=receiver;
            distance=sp.outletDistance-0.5*(sp.dx-distance);
        }
        else
        {
            float terminal=exitDir==axis ? receiver : exitDir.x!=0 ? side.x : side.y;
            if (terminal==BIG) continue;
            uint target=uint(int(c)+exitDir.x+int(sp.W)*exitDir.y);
            uint nr;
            control=face(target,terminal,exitDir,axis,pos,n,nr);
            distance=0.5*dist8(d)*(1.0/float(n)+1.0/float(nr));
        }
        float rock=bed+a.x;
        vec2 loss=entrain(a.y,rock,control,power*a.z/distance,ratio);
        if (n>1u) columns[i].xy=a.xy-loss.yx;
        float excess=min(control,rock)-(rock-loss.y);
        if (excess>0.0) atomicMax(S[15],floatBitsToUint(excess));
        total+=loss;
    }
    return total/float(n*n);
}


void solveBed(uint c,int gx,int gz,int lid,uint tile,bool inB)
{
    if (!enterDirtyTile(lid,tile)) return;
    uint src=pc.ping==0u ? F_PING_A : F_PING_B;
    uint dst=pc.ping==0u ? F_PING_B : F_PING_A;
    int bx=int(gl_WorkGroupID.x)*16, bz=int(gl_WorkGroupID.y)*16;
    int me=(gz-bz+1)*18+gx-bx+1;
    for(int j=lid;j<324;j+=256)
    {
        int x=bx+j%18-1,z=bz+j/18-1;
        s0[j]=s1[j]=exists(x,z) ? X[XI(src,uint(x)+uint(z)*sp.W)] : BIG;
    }
    barrier();
    float initial=s0[me],terminal=initial;
    bool mouth=inB && (U[UI(U_FLAGS,c)]&FLAG_POUR_THROAT)!=0u;
    int d=inB ? steepest(c) : 255;
    uint edges=inB ? U[UI(U_ROUTE,c)]>>8u : 0u;
    for(int k=0;k<KSWEEP;++k)
    {
        bool even=(k&1)==0;
        if (inB && terminal==BIG)
        {
            float receiver;
            vec2 side=vec2(BIG);
            bool ready=true;
            if (mouth) receiver=sp.outletControl;
            else
            {
                int dx=DX8[d],dz=DZ8[d];
                int nb=me+dx+18*dz;
                receiver=even?s0[nb]:s1[nb];
                ready=receiver!=BIG;
                if ((d&1)!=0 && resolution(U[UI(U_FLAGS,c)])>1u)
                {
                    if ((edges&(dx>0 ? 1u : 16u))!=0u)
                    {
                        side.x=even?s0[me+dx]:s1[me+dx];
                        ready=ready && side.x!=BIG;
                    }
                    if ((edges&(dz>0 ? 4u : 64u))!=0u)
                    {
                        side.y=even?s0[me+18*dz]:s1[me+18*dz];
                        ready=ready && side.y!=BIG;
                    }
                }
            }
            if (ready)
            {
                vec2 loss=incise(c,receiver,side,mouth);
                X[XI(F_LOSS_SOIL,c)]=loss.x;
                X[XI(F_LOSS_ROCK,c)]=loss.y;
                terminal=(F[FI(F_ZBED,c)]-loss.y)+max(0.0,F[FI(F_HREG,c)]-loss.x);
            }
        }
        if (even) s1[me]=terminal; else s0[me]=terminal;
        memoryBarrierBuffer();
        barrier();
    }
    if (inB) X[XI(dst,c)]=terminal;
    bool pending=inB && terminal==BIG;
    reportDirtyAndChange(lid,tile,pending || initial!=terminal,pending,0.0);
}

void commit(uint c,uint fl)
{
    float h=F[FI(F_HREG,c)],rock=F[FI(F_ZBED,c)];
    float soil=max(0.0,h-X[XI(F_LOSS_SOIL,c)]);
    float bed=rock-X[XI(F_LOSS_ROCK,c)];
    float mobile=(h-soil)*sp.cellArea, detached=(rock-bed)*sp.rockSoilDensityRatio*sp.cellArea;
    X[XI(F_SEDE,c)]=mobile+detached;
    float moment=0.0;
    if (mobile>0.0) moment=mobile*log(F[FI(F_D50,c)]);
    if (detached>0.0) moment+=detached*log(sp.substrate);
    X[XI(F_MOMENT,c)]=moment;
    if (soil==0.0) F[FI(F_D50,c)]=sp.substrate;
    if ((fl&FLAG_POUR_THROAT)!=0u) S[4]=floatBitsToUint(uintBitsToFloat(S[4])+((rock-bed)+(h-soil)));
    F[FI(F_HREG,c)]=soil;
    F[FI(F_ZBED,c)]=bed;
    F[FI(F_ZSURF,c)]=bed+soil;
    uint n=resolution(fl);
    if (n>1u)
        for(uint i=0u;i<n*n;++i) columns[firstColumn(fl)+i].x+=rock-bed;
}

void settle(uint c,uint fl)
{
    float volume=X[XI(F_IN,c)];
    float size=volume>0.0 ? exp(X[XI(F_IN_MOMENT,c)]/volume) : 0.0;
    if ((fl&FLAG_POUR_THROAT)!=0u)
    {
        S[16u+pc.ping]=floatBitsToUint(X[XI(F_PING_A,c)]);
        S[16u+S[13]+pc.ping]=floatBitsToUint(size);
    }
    float g=sp.depRatioG*sp.cellArea;
    float fraction=g/(g+sp.invRefRunoffScale*F[FI(F_Q,c)]);
    if (steepest(c)==255 && (fl&FLAG_POUR_THROAT)==0u) fraction=1.0;
    float deposit=volume*fraction/sp.cellArea;
    float soil=F[FI(F_HREG,c)];
    F[FI(F_D50,c)]=mixGrain(soil,F[FI(F_D50,c)],deposit,size);
    F[FI(F_HREG,c)]=soil+deposit;
    F[FI(F_ZSURF,c)]=F[FI(F_ZBED,c)]+(soil+deposit);
}

void main()
{
    uint p=pc.passId;
    if (p==26u) { if (gl_LocalInvocationIndex==0u) S[pc.checkChange&1u]=0u; return; }
    if (p==25u) { relaxActive(); return; }
    int x=int(gl_GlobalInvocationID.x), z=int(gl_GlobalInvocationID.y);
    uint c=uint(x)+uint(z)*sp.W;
    uint tile=gl_WorkGroupID.x+sp.tilesX*gl_WorkGroupID.y;
    if ((TileMeta[tile]&TILE_HAS_INBASIN)==0u) return;
    int lid=int(gl_LocalInvocationIndex);
    bool inB=exists(x,z);
    if (p==6u || p==8u || p==10u) { sweep(c,x,z,lid,tile,inB,p==6u,p==10u); return; }
    if (p==12u) { solveBed(c,x,z,lid,tile,inB); return; }
    if (p==5u || p==7u || p==11u || p==20u) initTileDirtyForSweep(lid,tile);
    if (!interior(x,z)) return;
    if (p==0u || p==1u || p==16u || p==22u) { materialPass(p,c,x,z,inB); return; }
    if (!inB) return;
    if (p==24u)
    {
        U[UI(U_ROUTE,c)]=0u;
        uint k=atomicAdd(S[0],1u);
        X[k]=uintBitsToFloat(c);
        return;
    }
    uint fl=U[UI(U_FLAGS,c)];
    bool mouth=(fl&FLAG_POUR_THROAT)!=0u;
    if (p==5u)
    {
        float level=mouth ? max(F[FI(F_ZSURF,c)],sp.outletControl) : BIG;
        X[XI(F_FILLED,c)]=X[XI(F_PING_B,c)]=level;
        X[XI(F_RANK,c)]=X[XI(F_RANK_B,c)]=0.0;
    }
    else if (p==7u || p==20u)
    {
        if (p==7u) buildNetwork(c,x,z,mouth);
        else X[XI(F_RANK,c)]=X[XI(F_RANK_B,c)]=0.0;
        X[XI(F_PING_A,c)]=X[XI(F_PING_B,c)]=0.0;
        X[XI(F_MASS_A,c)]=X[XI(F_MASS_B,c)]=0.0;
    }
    else if (p==17u) normalDepth(c,x,z);
    else if (p==14u) section(c,x,z);
    else if (p==15u) allocatePatch(c,fl);
    else if (p==9u) distributePower(c,fl);
    else if (p==23u) clastPass(c);
    else if (p==11u)
    {
        bool mobile=X[XI(F_MOBILITY,c)]>0.0 && (mouth || steepest(c)<8);
        X[XI(F_PING_A,c)]=X[XI(F_PING_B,c)]=mobile ? BIG : F[FI(F_ZSURF,c)];
        X[XI(F_LOSS_SOIL,c)]=X[XI(F_LOSS_ROCK,c)]=0.0;
    }
    else if (p==13u) commit(c,fl);
    else if (p==21u) settle(c,fl);
}
