import {
  Box3, BufferAttribute, BufferGeometry, Color, DynamicDrawUsage, Group, LineBasicMaterial,
  LineSegments, Matrix4, Quaternion, TextureLoader, Vector3,
} from "three";
import { FBXLoader } from "three/addons/loaders/FBXLoader.js";
import { mergeVertices } from "three/addons/utils/BufferGeometryUtils.js";
import maskUrl from "./assets/smpl_body_mask.png";
import { applyBodyShader } from "./hand-shader.js";
import { bodyJoints, bodyPoseWidth, joints, readRosPose, validBodyJoint, validJoint } from "./protocol.js";

const modelUrl = "/assets/mosh_cmu_7516_f_lbs_10_207_0_v1.0.2.fbx";
const pelvisFrame = ["L_Hip", "R_Hip", "Pelvis", "Spine1"];
const chestFrame = ["L_Shoulder", "R_Shoulder", "Spine3", "Neck"];
const epsilon = 1e-6;

function bindSmpl(model, mask) {
  const mesh = model.getObjectByProperty("isSkinnedMesh", true);
  // This FBX's node transforms start in a motion pose. Restore the skin's bind pose in meters.
  model.animations.length = 0;
  const geometry = mesh.geometry;
  geometry.morphAttributes = {};
  // The imported normals describe the motion pose. Compute smooth normals for the bind geometry.
  geometry.deleteAttribute("normal");
  mesh.geometry = mergeVertices(geometry);
  mesh.geometry.computeVertexNormals();
  mesh.morphTargetInfluences = undefined;
  mesh.morphTargetDictionary = undefined;
  mesh.pose();
  model.updateMatrixWorld(true);
  applyBodyShader(mesh, mask);

  const bones = Object.fromEntries(bodyJoints.map((name) => [
    name, mesh.skeleton.getBoneByName("m_mosh_cmu75_7516_" + name),
  ]));
  const names = new Map(bodyJoints.map((name) => [bones[name], name]));
  const rig = bodyJoints.map((name) => {
    const bone = bones[name];
    const child = bone.children.find((node) => names.has(node));
    return {
      name, bone, child: names.get(child),
      direction: child?.position.clone().normalize(),
      bindPosition: bone.position.clone(),
      bindRotation: bone.quaternion.clone(),
    };
  });
  const bind = Object.fromEntries(bodyJoints.map((name) => [name, bones[name].getWorldPosition(new Vector3())]));
  const x = new Vector3();
  const y = new Vector3();
  const z = new Vector3();
  const basis = new Matrix4();
  function frame(points, [left, right, base, end], rotation) {
    x.subVectors(points[left], points[right]).normalize();
    y.subVectors(points[end], points[base]).normalize();
    z.crossVectors(x, y);
    if (z.lengthSq() < epsilon) return false;
    z.normalize();
    y.crossVectors(z, x);
    rotation.setFromRotationMatrix(basis.makeBasis(x, y, z));
    return true;
  }
  const pelvisRotation = new Quaternion();
  const chestRotation = new Quaternion();
  frame(bind, pelvisFrame, pelvisRotation);
  frame(bind, chestFrame, chestRotation);
  const pelvisOffset = pelvisRotation.clone().invert().multiply(bones.Pelvis.getWorldQuaternion(new Quaternion()));
  const chestOffset = chestRotation.clone().invert().multiply(bones.Spine3.getWorldQuaternion(new Quaternion()));
  // The FBX faces +Z. The received pose convention has forward along -Z.
  const headOffset = new Quaternion().setFromAxisAngle(new Vector3(0, 1, 0), Math.PI)
    .multiply(bones.Head.getWorldQuaternion(new Quaternion()));

  const spine2 = new Vector3();
  const spine2Fraction = bones.Spine2.position.length() / (bones.Spine2.position.length() + bones.Spine3.position.length());
  const position = new Vector3();
  const from = new Vector3();
  const to = new Vector3();
  const parentInverse = new Quaternion();
  const worldRotation = new Quaternion();
  const swing = new Quaternion();
  function setWorldRotation(bone, rotation) {
    bone.quaternion.multiplyQuaternions(bone.parent.getWorldQuaternion(parentInverse).invert(), rotation);
  }

  return (points, headRotation) => {
    if (!frame(points, pelvisFrame, pelvisRotation) || !frame(points, chestFrame, chestRotation)) return false;
    // Effortless IK publishes Spine1 twice and uses both wrist poses for the extra hand records.
    spine2.copy(points.Spine2);
    if (spine2.equals(points.Spine1)) spine2.lerp(points.Spine3, spine2Fraction);

    for (const { name, bone, child, direction, bindPosition, bindRotation } of rig) {
      const target = name === "Spine2" ? spine2 : points[name];
      bone.quaternion.copy(bindRotation);
      if ((name === "L_Hand" && target.equals(points.L_Wrist)) || (name === "R_Hand" && target.equals(points.R_Wrist))) {
        bone.position.copy(bindPosition);
        continue;
      }
      // Keep the original inverse bind matrices so skinning follows the new segment lengths.
      bone.position.copy(bone.parent.worldToLocal(position.copy(target)));
      if (name === "Pelvis") {
        setWorldRotation(bone, pelvisRotation.multiply(pelvisOffset));
      } else if (name === "Spine3") {
        setWorldRotation(bone, chestRotation.multiply(chestOffset));
      } else if (name === "Head") {
        setWorldRotation(bone, worldRotation.multiplyQuaternions(headRotation, headOffset));
      } else if (child) {
        to.subVectors(child === "Spine2" ? spine2 : points[child], target);
        if (to.lengthSq() >= epsilon) {
          bone.getWorldQuaternion(worldRotation);
          from.copy(direction).applyQuaternion(worldRotation);
          swing.setFromUnitVectors(from, to.normalize());
          setWorldRotation(bone, worldRotation.premultiply(swing));
        }
      }
    }
    return true;
  };
}

export function createBodyView(axes, onLoad) {
  const object = new Group();
  const bounds = new Box3();
  const points = Object.fromEntries(bodyJoints.map((name) => [name, new Vector3()]));
  const vertexCount = (bodyJoints.length + joints.length * 2) * axes.length * 2;
  const positions = new BufferAttribute(new Float32Array(vertexCount * 3), 3).setUsage(DynamicDrawUsage);
  const colors = new BufferAttribute(new Float32Array(vertexCount * 3), 3);
  const axisColors = axes.map(({ color }) => new Color(color));
  for (let i = 0; i < vertexCount; i++) {
    const { r, g, b } = axisColors[Math.floor(i / 2) % axes.length];
    colors.setXYZ(i, r, g, b);
  }
  const geometry = new BufferGeometry();
  geometry.setAttribute("position", positions);
  geometry.setAttribute("color", colors);
  geometry.setDrawRange(0, 0);
  const markers = new LineSegments(geometry, new LineBasicMaterial({
    vertexColors: true, transparent: true, depthTest: false, depthWrite: false,
  }));
  markers.frustumCulled = false;
  markers.renderOrder = 5;

  const position = new Vector3();
  const endpoint = new Vector3();
  const rotation = new Quaternion();
  const headRotation = new Quaternion();
  let count = 0;
  let complete = false;
  let model, solve, loading;
  let previous = [];

  function appendPose(data, offset, size, point = position, orientation = rotation) {
    readRosPose(data, offset, point, orientation);
    bounds.expandByPoint(point);
    for (const { dir } of axes) {
      endpoint.copy(dir).applyQuaternion(orientation).multiplyScalar(size).add(point);
      positions.setXYZ(count++, point.x, point.y, point.z);
      positions.setXYZ(count++, endpoint.x, endpoint.y, endpoint.z);
    }
  }

  function updateModel() {
    if (model) {
      model.visible = complete && solve(points, headRotation);
    } else if (complete && !loading) {
      loading = Promise.all([new FBXLoader().loadAsync(modelUrl), new TextureLoader().loadAsync(maskUrl)])
        .then(([loadedModel, mask]) => {
          solve = bindSmpl(loadedModel, mask);
          model = loadedModel;
          object.add(model);
          updateModel();
          onLoad();
        })
        .catch((error) => console.error("SMPL model could not be loaded", error));
    }
  }

  return {
    object, bounds, jointAxes: markers,
    update(body, leftHand, rightHand) {
      const data = [body, leftHand, rightHand];
      if (data.every((frame, index) => frame === previous[index])) return false;
      const bodyChanged = body !== previous[0];
      previous = data;
      count = 0;
      bounds.makeEmpty();
      let received = 0;
      for (const [index, name] of bodyJoints.entries()) {
        if (!validBodyJoint(body, index)) continue;
        appendPose(body, index * bodyPoseWidth, 0.05, points[name], name === "Head" ? headRotation : rotation);
        received++;
      }
      complete = received === bodyJoints.length;
      for (const hand of [leftHand, rightHand]) {
        for (let index = 0; index < joints.length; index++) {
          if (validJoint(hand, index)) appendPose(hand, 1 + index * 8, 0.022);
        }
      }
      geometry.setDrawRange(0, count);
      positions.needsUpdate = true;
      if (bodyChanged) updateModel();
      return true;
    },
  };
}
